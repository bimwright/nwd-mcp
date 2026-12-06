using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace Bimwright.Nwd.Shared.Handlers;

/// <summary>
/// Converts a <c>send_code</c> script's return value into JSON for <c>data.result</c> (ipt-mcp ScriptResultToken parity):
/// anonymous objects, POCOs, dictionaries and arrays become JSON objects and arrays instead of their ToString text.
/// Navisworks API objects are refused, also when nested, because they are not DTOs: a ModelItem reaches the whole model
/// tree through Parent and Children. Serialization and JToken graphs are bounded by <see cref="MaxNodes"/> so a massive
/// object graph returns a clean error instead of hanging the UI thread or exhausting memory. Host-free so it is unit-tested.
/// </summary>
public static class ScriptResultToken
{
    public const string ApiObjectError =
        "The script ran, but its return value contains a Navisworks API object. Return a DTO instead: an anonymous object, primitives, arrays or a JObject.";

    public const string NodeLimitError =
        "The script ran, but its return value exceeded the maximum JSON node limit (100,000 nodes). Filter, aggregate, or project fewer items in the script before returning.";

    public const string DepthLimitError =
        "The script ran, but its return value exceeded the maximum JSON nesting depth (64). Flatten or summarize the object graph before returning.";

    internal const int MaxDepth = 64;
    internal const int MaxNodes = 100_000;

    private static readonly JsonSerializer Serializer = JsonSerializer.Create(new JsonSerializerSettings
    {
        ContractResolver = new RefuseApiTypes(),
        ReferenceLoopHandling = ReferenceLoopHandling.Error,
        MaxDepth = MaxDepth,
        Converters = { new Newtonsoft.Json.Converters.StringEnumConverter() },   // enums by name, as before
    });

    /// <summary>
    /// The token for <c>data.result</c>, or null for a null value. On failure <paramref name="error"/> carries the
    /// agent-facing message and the handler sets <c>ok=false</c>.
    /// </summary>
    public static JToken? ToResultToken(object? value, out string? error)
    {
        error = null;
        switch (value)
        {
            case null:
                return null;
            case JToken token:
                if (!CheckJTokenLimits(token, MaxNodes, MaxDepth, out error))
                    return null;
                return token;
        }
        if (IsApiType(value.GetType()))
        {
            error = ApiObjectError;
            return null;
        }
        try
        {
            using (var writer = new BoundedJTokenWriter(MaxNodes, MaxDepth))
            {
                Serializer.Serialize(writer, value);
                return writer.Token;
            }
        }
        catch (Exception ex) when (FromApiType(ex))
        {
            error = ApiObjectError;
            return null;
        }
        catch (Exception ex) when (FromDepthLimit(ex))
        {
            error = DepthLimitError;
            return null;
        }
        catch (Exception ex) when (FromNodeLimit(ex))
        {
            error = NodeLimitError;
            return null;
        }
        catch (Exception ex) when (ex is JsonException || ex is InvalidOperationException || ex is NotSupportedException)
        {
            error = $"The script ran, but its return value is not JSON-serializable ({ex.GetType().Name}: {ex.Message}). "
                    + "Return a DTO: an anonymous object, primitives, arrays or a JObject.";
            return null;
        }
    }

    private static bool CheckJTokenLimits(JToken root, int maxNodes, int maxDepth, out string? error)
    {
        error = null;
        var count = 0;
        var stack = new Stack<(JToken Token, int Depth)>();
        var rootDepth = IsNestingContainer(root) ? 1 : 0;
        if (rootDepth > maxDepth)
        {
            error = DepthLimitError;
            return false;
        }
        stack.Push((root, rootDepth));
        while (stack.Count > 0)
        {
            var (current, depth) = stack.Pop();
            count++;
            if (count > maxNodes)
            {
                error = NodeLimitError;
                return false;
            }
            if (current is JContainer container)
            {
                for (var child = container.First; child != null; child = child.Next)
                {
                    var childDepth = IsNestingContainer(child) ? depth + 1 : depth;
                    if (childDepth > maxDepth)
                    {
                        error = DepthLimitError;
                        return false;
                    }
                    stack.Push((child, childDepth));
                }
            }
        }
        return true;
    }

    private static bool IsNestingContainer(JToken token)
        => token is JObject || token is JArray || token is JConstructor;

    private static bool FromApiType(Exception? ex)
    {
        for (; ex != null; ex = ex.InnerException)
            if (ex is ApiTypeException) return true;
        return false;
    }

    private static bool FromNodeLimit(Exception? ex)
    {
        for (; ex != null; ex = ex.InnerException)
            if (ex is NodeLimitExceededException) return true;
        return false;
    }

    private static bool FromDepthLimit(Exception? ex)
    {
        for (; ex != null; ex = ex.InnerException)
            if (ex is DepthLimitExceededException) return true;
        return false;
    }

    /// <summary>A Navisworks API object. Its enums are plain values (written by name), so they pass.</summary>
    internal static bool IsApiType(Type t)
        => !t.IsEnum && (t.IsCOMObject || (t.Namespace?.StartsWith("Autodesk.Navisworks", StringComparison.Ordinal) ?? false));

    private sealed class ApiTypeException : JsonSerializationException
    {
        public ApiTypeException(Type t) : base("Navisworks API type " + t.FullName) { }
    }

    private sealed class NodeLimitExceededException : JsonSerializationException
    {
        public NodeLimitExceededException(int maxNodes) : base($"JSON node limit exceeded ({maxNodes}).") { }
    }

    private sealed class DepthLimitExceededException : JsonSerializationException
    {
        public DepthLimitExceededException(int maxDepth) : base($"JSON nesting depth exceeded ({maxDepth}).") { }
    }

    private sealed class RefuseApiTypes : DefaultContractResolver
    {
        protected override JsonContract CreateContract(Type objectType)
        {
            if (IsApiType(objectType)) throw new ApiTypeException(objectType);
            return base.CreateContract(objectType);
        }
    }

    private sealed class BoundedJTokenWriter : JTokenWriter
    {
        private readonly int _maxNodes;
        private readonly int _maxDepth;
        private int _nodes;
        private int _depth;

        public BoundedJTokenWriter(int maxNodes, int maxDepth)
        {
            _maxNodes = maxNodes;
            _maxDepth = maxDepth;
        }

        private void CountNode()
        {
            _nodes++;
            if (_nodes > _maxNodes)
                throw new NodeLimitExceededException(_maxNodes);
        }

        private void EnterContainer()
        {
            _depth++;
            if (_depth > _maxDepth)
                throw new DepthLimitExceededException(_maxDepth);
            CountNode();
        }

        private void LeaveContainer()
        {
            if (_depth > 0) _depth--;
        }

        public override void WriteStartObject() { EnterContainer(); base.WriteStartObject(); }
        public override void WriteEndObject() { LeaveContainer(); base.WriteEndObject(); }
        public override void WriteStartArray() { EnterContainer(); base.WriteStartArray(); }
        public override void WriteEndArray() { LeaveContainer(); base.WriteEndArray(); }
        public override void WriteStartConstructor(string name) { EnterContainer(); base.WriteStartConstructor(name); }
        public override void WriteEndConstructor() { LeaveContainer(); base.WriteEndConstructor(); }
        public override void WritePropertyName(string name) { CountNode(); base.WritePropertyName(name); }
        public override void WriteNull() { CountNode(); base.WriteNull(); }
        public override void WriteUndefined() { CountNode(); base.WriteUndefined(); }
        public override void WriteRaw(string? json) { CountNode(); base.WriteRaw(json); }
        public override void WriteValue(string? value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(int value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(uint value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(long value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(ulong value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(float value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(double value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(bool value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(short value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(ushort value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(char value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(byte value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(sbyte value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(decimal value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(DateTime value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(DateTimeOffset value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(byte[]? value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(TimeSpan value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(Guid value) { CountNode(); base.WriteValue(value); }
        public override void WriteValue(Uri? value) { CountNode(); base.WriteValue(value); }
    }
}
