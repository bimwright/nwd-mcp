using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Bimwright.Nwd.Shared.Infrastructure;
using Bimwright.Nwd.Shared.Logging;
using Bimwright.Nwd.Shared.Plugin;
using Bimwright.Nwd.Shared.Security;
using Bimwright.Nwd.Shared.ToolCatalog;
using Bimwright.Nwd.Shared.Views.Toast;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NW = Autodesk.Navisworks.Api;

namespace Bimwright.Nwd.Shared.Transport;

public sealed class TcpTransportServer : IDisposable
{
    private readonly PluginOptions _options;
    private readonly string _descriptorDir;
    private readonly object _lifecycle = new object();
    private readonly Dictionary<TcpClient, Thread> _clients = new Dictionary<TcpClient, Thread>();
    private readonly CancellationTokenSource _stop = new CancellationTokenSource();
    private readonly Limits _limits;
    private bool _started;
    private bool _disposed;
    private TcpListener? _listener;
    private Thread? _acceptThread;
    private Timer? _heartbeatTimer;
    private volatile bool _running;
    private int _activeClients;
    private long _lastCommandUtcTicks;
    private volatile string? _documentTitle;
    private volatile string? _documentPath;
    private string _authToken = "";
    private string _targetId = "";
    private int _processId;
    private DateTime? _processStartUtc;
    private CommandDispatcher? _dispatcher;
    private IReadOnlyDictionary<string, INwdCommand>? _handlers;

    public TcpTransportServer(PluginOptions options, string descriptorDir) : this(options, descriptorDir, new Limits()) { }

    internal TcpTransportServer(PluginOptions options, string descriptorDir, Limits limits)
    {
        _options = options;
        _descriptorDir = descriptorDir;
        _limits = limits;
    }

    internal sealed class Limits
    {
        internal int Clients = 32;
        internal int FrameBytes = NwdCommandEnvelope.MaxSerializedBytes;
        internal int PreAuthReadTimeoutMs = 15000;
        internal int ReadTimeoutMs = 120000;
        internal int WriteTimeoutMs = 30000;
        internal int StopTimeoutMs = 2000;
    }

    public int Port { get; private set; }
    /// <summary>A gateway can connect: the accept loop runs. It ends when the server stops or the listener fails.</summary>
    public bool IsListening => _acceptThread?.IsAlive == true;
    public string AuthToken => _authToken;
    public string TargetId => _targetId;
    public int ActiveClientCount => Volatile.Read(ref _activeClients);

    public DateTime? LastCommandUtc
    {
        get
        {
            var ticks = Interlocked.Read(ref _lastCommandUtcTicks);
            return ticks == 0 ? null : new DateTime(ticks, DateTimeKind.Utc);
        }
    }

    /// <summary>Reads the open document's lifetime id (document_target_v1). Set by the plug-in; UI thread only.</summary>
    public Func<DocumentStamp>? ReadDocument { get; set; }

    /// <summary>Command name, response JSON, success, error message. Skips health_check.</summary>
    public Action<string, string, bool, string?>? CommandCompleted { get; set; }

    /// <summary>Rich call record for in-memory History Activities UI. Skips health_check and set_tool_catalog.</summary>
    public Action<McpCallEntry>? SessionCallRecorded { get; set; }

    /// <summary>
    /// The gateway's client_name for each authorized command, health checks included, so the toast title always names
    /// the latest agent (null from older gateways).
    /// </summary>
    public Action<string?>? ClientNameSeen { get; set; }

    public void Start(IReadOnlyDictionary<string, INwdCommand> handlers)
    {
        lock (_lifecycle)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(TcpTransportServer));
            if (_started) throw new InvalidOperationException("A transport may only be started once.");
            _started = true;
            try
            {
                _authToken = AuthTokenGenerator.Generate();
                using (var current = Process.GetCurrentProcess())
                {
                    _processId = current.Id;
                    try { _processStartUtc = TruncateToMilliseconds(current.StartTime.ToUniversalTime()); }
                    catch { _processStartUtc = null; } // Readers then report identity_verified=false.
                }
                _targetId = $"navis-{_options.NavisworksYear}-{_processId}";
                _handlers = handlers;
                _dispatcher = new CommandDispatcher(handlers, 10 * 1024 * 1024);
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start(); // Reserve the endpoint before publishing readiness.
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                RefreshDocumentInfo();
                WriteDescriptor(requireOwnership: false);
                _running = true;
                var listener = _listener;
                _acceptThread = new Thread(() => AcceptLoop(listener)) { IsBackground = true, Name = "BimwrightNwd-TcpAccept" };
                _acceptThread.Start();
                _heartbeatTimer = new Timer(_ => Heartbeat(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
            }
            catch
            {
                _disposed = true;
                _running = false;
                _stop.Cancel();
                _heartbeatTimer?.Dispose();
                try { _listener?.Stop(); } catch { }
                TargetDescriptorWriter.Delete(_descriptorDir, _options.NavisworksYear, Process.GetCurrentProcess().Id, _authToken);
                throw;
            }
        }
    }

    public void Dispose()
    {
        Thread[] workers;
        lock (_lifecycle)
        {
            if (_disposed) return;
            _disposed = true;
            _running = false;
            _stop.Cancel();
            _heartbeatTimer?.Dispose();
            try { _listener?.Stop(); } catch { }
            foreach (var client in _clients.Keys) try { client.Close(); } catch { }
            workers = new Thread[_clients.Count];
            _clients.Values.CopyTo(workers, 0);
            TargetDescriptorWriter.Delete(_descriptorDir, _options.NavisworksYear, Process.GetCurrentProcess().Id, _authToken);
            ToolCatalogStore.Clear();
        }
        // UI marshaling is cancellable, so unload never waits for its own UI queue.
        // Work already executing in the host is not forcibly interrupted or retried.
        var remaining = Stopwatch.StartNew();
        Join(_acceptThread);
        foreach (var worker in workers) Join(worker);
        void Join(Thread? thread)
        {
            var budget = _limits.StopTimeoutMs - (int)remaining.ElapsedMilliseconds;
            if (thread != null && thread != Thread.CurrentThread && budget > 0) thread.Join(budget);
        }
    }

    private void AcceptLoop(TcpListener listener)
    {
        while (_running)
        {
            TcpClient client;
            try { client = listener.AcceptTcpClient(); }
            catch { return; }
            lock (_lifecycle)
            {
                if (!_running || _clients.Count >= _limits.Clients) { client.Close(); continue; }
                client.SendTimeout = _limits.WriteTimeoutMs;
                var thread = new Thread(() => RunClient(client)) { IsBackground = true, Name = "BimwrightNwd-TcpClient" };
                _clients.Add(client, thread);
                Interlocked.Increment(ref _activeClients);
                thread.Start();
            }
        }
    }

    // On .NET Framework an exception that leaves a thread ends the whole Navisworks process. HandleClient catches
    // its own errors once it runs; a failure to compile it (a dependency member missing at runtime, as with an
    // older Newtonsoft.Json in the host) is thrown here instead. Drop that one connection, never the host.
    private void RunClient(TcpClient client)
    {
        try { HandleClient(client); }
        catch
        {
            try { client.Close(); } catch { }
            bool removed;
            lock (_lifecycle) removed = _clients.Remove(client);
            if (removed) Interlocked.Decrement(ref _activeClients);
        }
    }

    private void HandleClient(TcpClient client)
    {
        try
        {
            using (client)
            using (var stream = client.GetStream())
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true })
            {
                var reader = new FrameReader(client, stream, _limits);
                var authenticated = false;
                // Connection-scoped runtime policy flags tighten monotonically from host options and never loosen on later frames.
                var connReadOnly = _options.ReadOnly;
                var connEnableSendCode = _options.EnableSendCode;
                var connEnableToolBaker = _options.EnableToolBaker;
                var connEnableAdaptiveBake = _options.EnableAdaptiveBake;
                string? line;
                while (_running && (line = reader.ReadLine(authenticated ? _limits.ReadTimeoutMs : Math.Min(_limits.PreAuthReadTimeoutMs, _limits.ReadTimeoutMs))) != null)
                {
                    NwdCommandEnvelope? env;
                    try
                    {
                        env = JsonConvert.DeserializeObject<NwdCommandEnvelope>(line);
                    }
                    catch
                    {
                        break;
                    }
                    if (env == null)
                    {
                        break;
                    }
                    if (!TokenComparison.FixedTimeEquals(_authToken, env.AuthToken))
                    {
                        if (_running)
                        {
                            try { writer.WriteLine(ErrorJson("UNAUTHORIZED", "Invalid authorization token.")); }
                            catch { }
                        }
                        break;
                    }
                    authenticated = true;
                    if (env.Runtime is { } runtime)
                    {
                        if (runtime.ReadOnly == true) connReadOnly = true;
                        if (runtime.EnableSendCode == false) connEnableSendCode = false;
                        if (runtime.EnableToolBaker == false) connEnableToolBaker = false;
                        if (runtime.EnableAdaptiveBake == false) connEnableAdaptiveBake = false;
                    }

                    string responseJson = "";
                    string? commandName = null;
                    string? paramsJson = null;
                    bool? recordCalls = null;
                    var timeoutMs = 0;
                    var clientDisconnected = false;
                    var clock = Stopwatch.StartNew();
                    try
                    {
                        if (env.TimeoutMs <= 0)
                        {
                            responseJson = ErrorJson("INVALID_ARGUMENT", "timeout_ms must be positive.");
                        }
                        else if (string.Equals(env.Command?.Trim(), "set_tool_catalog", StringComparison.Ordinal))
                        {
                            var catalogError = ToolCatalogStore.AcceptJson(env.Params);
                            var catalogResult = catalogError == null
                                ? NwdCommandResult.Success(env.Id, new JObject { ["accepted"] = true, ["count"] = ToolCatalogStore.Snapshot().Length }, BusyMeta())
                                : NwdCommandResult.Fail(env.Id, "INVALID_ARGUMENT", catalogError, BusyMeta());
                            responseJson = JsonConvert.SerializeObject(catalogResult);
                        }
                        else
                        {
                            using var requestStop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                            // A second before the gateway gives up, so the gateway reads this plug-in's own answer
                            // (HOST_BUSY at the start deadline, or TIMEOUT for a started command).
                            requestStop.CancelAfter(Math.Max(1000, env.TimeoutMs - 1000));
                            try { ClientNameSeen?.Invoke(env.ClientName); } catch { }
                            var cmd = env.Command ?? string.Empty;
                            commandName = cmd;
                            timeoutMs = env.TimeoutMs;
                            recordCalls = env.RecordCalls;
                            paramsJson = env.Params != null ? env.Params.ToString(Formatting.None) : null;
                            NwdCommandResult? result = null;
                            var deadline = NwdCommandContext.DeadlineFor(DateTime.UtcNow, env.TimeoutMs);
                            const int DispatchQueued = 0, DispatchStarted = 1, DispatchDisconnected = 2;
                            var dispatchState = DispatchQueued;
                            void Dispatch()
                            {
                                if (Interlocked.CompareExchange(ref dispatchState, DispatchStarted, DispatchQueued) != DispatchQueued)
                                    return;
                                lock (_lifecycle)
                                    if (!_running) throw new OperationCanceledException(_stop.Token);
                                // Queued behind other work past its start deadline: never start it late (FC-BUSY-03).
                                if (DateTime.UtcNow >= deadline)
                                {
                                    result = NwdCommandResult.Fail(env.Id, HostBusyPolicy.Code,
                                        HostBusyPolicy.ExpiredMessage(cmd, env.TimeoutMs), BusyMeta());
                                    return;
                                }
                                // A modal dialog's message loop runs queued work: never start a command inside it.
                                if (!NwdCommandCatalog.RunsOffUiThread(cmd)
                                    && HostBusyPolicy.RefusesForModal(cmd, ModalDialogProbe.IsOpen(out var uiDialog)))
                                {
                                    result = NwdCommandResult.Fail(env.Id, HostBusyPolicy.Code,
                                        HostBusyPolicy.ModalMessage(cmd, uiDialog), BusyMeta());
                                    return;
                                }
                                var context = new NwdCommandContext
                                {
                                    ReadOnly = connReadOnly,
                                    EnableSendCode = connEnableSendCode,
                                    EnableToolBaker = connEnableToolBaker,
                                    EnableAdaptiveBake = connEnableAdaptiveBake,
                                    NavisworksYear = _options.NavisworksYear,
                                    TargetId = _targetId,
                                    Commands = _handlers,
                                    DeadlineUtc = deadline,
                                    TimeoutMs = env.TimeoutMs,
                                    CancellationToken = requestStop.Token,
                                    DocumentTarget = env.DocumentTarget,
                                    ReadDocument = ReadDocument
                                };
                                result = _dispatcher!.Dispatch(context, env);
                                if (!NwdCommandCatalog.RunsOffUiThread(cmd))
                                    RefreshDocumentInfo();
                            }

                            // send_code compiles here, off the UI thread, and marshals only the script run
                            // onto it (SendCodeHandler); report_task_result touches no Navisworks API.
                            if (NwdCommandCatalog.RunsOffUiThread(cmd))
                                Dispatch();
                            else if (cmd == "health_check")
                            {
                                // FC-BUSY-05: health answers while Navisworks is busy, from this thread.
                                var modal = ModalDialogProbe.IsOpen(out _);
                                var startBy = DateTime.UtcNow.AddMilliseconds(HostBusyPolicy.HealthUiWaitMs);
                                if (modal || !NavisworksUiThreadInvoker.TryInvoke(Dispatch, startBy < deadline ? startBy : deadline, requestStop.Token))
                                    result = BusyHealth(modal);
                            }
                            // FC-BUSY-01: refuse before queueing while a modal dialog waits for the user.
                            else if (HostBusyPolicy.RefusesForModal(cmd, ModalDialogProbe.IsOpen(out var dialog)))
                                result = NwdCommandResult.Fail(env.Id, HostBusyPolicy.Code, HostBusyPolicy.ModalMessage(cmd, dialog), BusyMeta());
                            else
                            {
                                using var disconnectGuard = new Timer(_ =>
                                {
                                    if (Volatile.Read(ref dispatchState) != DispatchQueued) return;
                                    if (!IsSocketDisconnected(client)) return;
                                    if (Interlocked.CompareExchange(ref dispatchState, DispatchDisconnected, DispatchQueued) == DispatchQueued)
                                    {
                                        try { requestStop.Cancel(); }
                                        catch (ObjectDisposedException) { }
                                    }
                                }, null, 50, 50);
                                bool invoked;
                                try
                                {
                                    invoked = NavisworksUiThreadInvoker.TryInvoke(Dispatch, deadline, requestStop.Token);
                                }
                                finally
                                {
                                    Interlocked.CompareExchange(ref dispatchState, DispatchStarted, DispatchQueued);
                                    disconnectGuard.Change(Timeout.Infinite, Timeout.Infinite);
                                }
                                if (Volatile.Read(ref dispatchState) == DispatchDisconnected)
                                    clientDisconnected = true;
                                else if (!invoked)
                                    result = NwdCommandResult.Fail(env.Id, HostBusyPolicy.Code, HostBusyPolicy.ExpiredMessage(cmd, env.TimeoutMs), BusyMeta());
                            }
                            if (!clientDisconnected)
                            {
                                TouchLastCommand();
                                responseJson = JsonConvert.SerializeObject(result);
                                clock.Stop();
                                var ok = result != null && result.Ok;
                                var errMsg = result?.Error?.Message;
                                NotifyCompleted(cmd, responseJson, ok, errMsg);
                                NotifySessionCall(cmd, paramsJson, result?.Data, responseJson, ok, clock.ElapsedMilliseconds, errMsg, env.ClientName);
                                NwdCallLog.Record(cmd, paramsJson, ok, clock.ElapsedMilliseconds, errMsg, responseJson, recordCalls);
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // Commands that never started return HOST_BUSY above; this one started (FC-BUSY-04).
                        clock.Stop();
                        var timeoutMsg = HostBusyPolicy.StartedTimeoutMessage(commandName ?? "command", timeoutMs);
                        responseJson = ErrorJson("TIMEOUT", timeoutMsg);
                        if (commandName != null)
                        {
                            TouchLastCommand();
                            NotifyCompleted(commandName, responseJson, false, timeoutMsg);
                            NotifySessionCall(commandName, paramsJson, null, responseJson, false, clock.ElapsedMilliseconds, timeoutMsg, env?.ClientName);
                            NwdCallLog.Record(commandName, paramsJson, false, clock.ElapsedMilliseconds, timeoutMsg, responseJson, recordCalls);
                        }
                    }
                    catch (Exception ex)
                    {
                        clock.Stop();
                        var safeMessage = ErrorSanitizer.Sanitize(ex);
                        responseJson = ErrorJson("API_ERROR", $"dispatch error: {safeMessage}");
                        if (commandName != null)
                        {
                            TouchLastCommand();
                            NotifyCompleted(commandName, responseJson, false, safeMessage);
                            NotifySessionCall(commandName, paramsJson, null, responseJson, false, clock.ElapsedMilliseconds, safeMessage, env?.ClientName);
                            NwdCallLog.Record(commandName, paramsJson, false, clock.ElapsedMilliseconds, safeMessage, responseJson, recordCalls);
                        }
                    }
                    if (!_running || clientDisconnected) break;
                    writer.WriteLine(responseJson);
                }
            }
        }
        catch
        {
            // client disconnect or IO error
        }
        finally
        {
            lock (_lifecycle) _clients.Remove(client);
            Interlocked.Decrement(ref _activeClients);
        }
    }

    private void TouchLastCommand()
    {
        Interlocked.Exchange(ref _lastCommandUtcTicks, DateTime.UtcNow.Ticks);
    }

    private void NotifyCompleted(string? command, string responseJson, bool success, string? errorMessage)
    {
        if (!ToastCommands.ShouldToast(command))
            return;
        try
        {
            CommandCompleted?.Invoke(command!, responseJson, success, errorMessage);
        }
        catch
        {
        }
    }

    private void NotifySessionCall(
        string? command,
        string? paramsJson,
        object? resultData,
        string responseJson,
        bool success,
        long durationMs,
        string? errorMessage,
        string? clientName)
    {
        if (SessionCallRecorded == null || !ToastCommands.ShouldToast(command))
            return;
        try
        {
            var dataJson = resultData != null ? JsonConvert.SerializeObject(resultData, Formatting.None) : null;
            var effectiveSuccess = success;
            var effectiveError = errorMessage;
            if (effectiveSuccess && !string.IsNullOrEmpty(dataJson))
            {
                try
                {
                    if (JToken.Parse(dataJson!) is JObject dataObj)
                    {
                        var innerOk = dataObj["ok"] ?? dataObj["success"];
                        if (innerOk != null && innerOk.Type == JTokenType.Boolean && !innerOk.Value<bool>())
                        {
                            effectiveSuccess = false;
                            effectiveError ??= dataObj["error"]?.ToString();
                        }
                    }
                }
                catch
                {
                }
            }

            var catalogEntry = ToolCatalogStore.FindTool(command);
            var toolDesc = catalogEntry?.Description;
            var toastSummary = ToastContentBuilder.BuildCompleted(
                command!, responseJson, effectiveSuccess, effectiveError, toolDesc);
            bool? isReadOnly = NwdCommandCatalog.TryGet(command!, out var cmdInfo)
                ? cmdInfo.IsReadOnly
                : (bool?)null;

            SessionCallRecorded.Invoke(new McpCallEntry
            {
                ToolName = command!,
                Success = effectiveSuccess,
                DurationMs = durationMs,
                ParamsJson = paramsJson,
                ResultJson = dataJson,
                ErrorMessage = effectiveError,
                Summary = toastSummary?.Body,
                ToolDescription = toolDesc,
                ServerDescription = catalogEntry?.FullDescriptionEn,
                IsReadOnly = isReadOnly,
                ClientName = clientName
            });
        }
        catch
        {
        }
    }

    private JObject? _pluginIdentity;

    private NwdResponseMeta BusyMeta() => new() { TargetId = _targetId, NavisworksYear = _options.NavisworksYear };

    /// <summary>
    /// Health while Navisworks is busy (FC-BUSY-05), built without the UI thread or the Navisworks API: the cached
    /// document title, no document_id (so verify cannot confirm a document it could not read).
    /// </summary>
    private NwdCommandResult BusyHealth(bool modalOpen)
    {
        _pluginIdentity ??= RuntimeIdentity.Capture(typeof(TcpTransportServer).Assembly, "plugin", _options.NavisworksYear);
        var data = new JObject
        {
            ["healthy"] = true,
            ["navisworks_year"] = _options.NavisworksYear,
            ["process_id"] = _processId,
            ["has_document"] = _documentTitle != null,
            ["document_title"] = _documentTitle,
            ["setup_plugin"] = _pluginIdentity.DeepClone(),
            ["answered_without_ui_thread"] = true,
            ["modal_dialog"] = ModalDialogProbe.Probe(),
        }.WithHostBusy(modalOpen, uiThreadBusy: !modalOpen);
        return NwdCommandResult.Success(Guid.Empty, data, BusyMeta());
    }

    private string ErrorJson(string code, string message)
    {
        var meta = new NwdResponseMeta { TargetId = _targetId, NavisworksYear = _options.NavisworksYear };
        var r = NwdCommandResult.Fail(Guid.Empty, code, message, meta);
        return JsonConvert.SerializeObject(r);
    }

    /// <summary>
    /// Reads the active document's title and path. Call on the Navisworks UI thread only
    /// (Start from OnLoaded, after each dispatched command, and from the Idle hook); the heartbeat
    /// timer reuses the cached values because the API is not valid on its thread.
    /// </summary>
    public void RefreshDocumentInfo(bool force = false)
    {
        string? title = null;
        string? path = null;
        try
        {
            var doc = NW.Application.ActiveDocument;
            if (doc != null && !doc.IsClear)
            {
                title = doc.Title;
                path = doc.FileName;
            }
        }
        catch {}

        if (!force && title == _documentTitle && path == _documentPath)
            return;
        _documentTitle = title;
        _documentPath = path;
        lock (_lifecycle)
            if (_running) WriteDescriptor();
    }

    private void Heartbeat()
    {
        lock (_lifecycle)
        {
            if (!_running) return;
            try { WriteDescriptor(); }
            catch { } // No persistent diagnostic fallback or repeated-error storm.
        }
    }

    private void WriteDescriptor(bool requireOwnership = true)
    {
        var title = _documentTitle;
        var path = _documentPath;
        var d = new TargetDescriptor
        {
            SchemaVersion = TargetDescriptor.CurrentSchemaVersion,
            HostApp = "navisworks",
            HostYear = _options.NavisworksYear,
            Pid = _processId,
            ProcessStartUtc = _processStartUtc,
            Transport = "tcp",
            Capabilities = new[] { DocumentTargetPolicy.Protocol, Bimwright.Nwd.Shared.Scripting.ScriptProtocol.Capability, "tool_catalog" },
            TargetId = _targetId,
            NavisworksYear = _options.NavisworksYear,
            ProcessId = _processId,
            HostProduct = "Manage",
            Port = Port,
            AuthToken = _authToken,
            DocumentTitle = title,
            DocumentPath = path,
            LastHeartbeatUtc = DateTimeOffset.UtcNow
        };
        TargetDescriptorWriter.Write(_descriptorDir, d, requireOwnership);
    }

    private static DateTime TruncateToMilliseconds(DateTime value)
        => new DateTime(value.Ticks - value.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);

    private static bool IsSocketDisconnected(TcpClient client)
    {
        try
        {
            var socket = client.Client;
            if (socket == null || !socket.Connected) return true;
            return socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0;
        }
        catch
        {
            return true;
        }
    }

    private sealed class FrameReader
    {
        private readonly TcpClient _client;
        private readonly NetworkStream _stream;
        private readonly Limits _limits;
        private readonly byte[] _buffer = new byte[4096];
        private int _position;
        private int _length;

        internal FrameReader(TcpClient client, NetworkStream stream, Limits limits)
        { _client = client; _stream = stream; _limits = limits; }

        internal string? ReadLine(int timeoutMs)
        {
            var clock = Stopwatch.StartNew();
            using (var frame = new MemoryStream())
            {
                while (true)
                {
                    if (_position == _length)
                    {
                        var remaining = timeoutMs - (int)clock.ElapsedMilliseconds;
                        if (remaining <= 0) throw new IOException("Request frame timed out.");
                        _client.ReceiveTimeout = remaining;
                        _length = _stream.Read(_buffer, 0, _buffer.Length);
                        _position = 0;
                        if (_length == 0) return null; // A partial line is not a command.
                    }
                    var value = _buffer[_position++];
                    if (value == '\n') return new UTF8Encoding(false, true).GetString(frame.ToArray()).TrimEnd('\r');
                    if (frame.Length >= _limits.FrameBytes) throw new InvalidDataException("Request frame is too large.");
                    frame.WriteByte(value);
                }
            }
        }
    }
}

internal static class AuthTokenGenerator
{
    public static string Generate()
    {
        using var rng = System.Security.Cryptography.RandomNumberGenerator.Create();
        var bytes = new byte[32];
        rng.GetBytes(bytes);
        return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
    }
}
