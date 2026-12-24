using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Nwd.Shared.Infrastructure;
using Bimwright.Nwd.Shared.Plugin;
using Bimwright.Nwd.Shared.Security;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

public sealed class TargetDescriptorAclTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nwd-acl-" + Guid.NewGuid().ToString("N"));

    public TargetDescriptorAclTests() => Directory.CreateDirectory(_dir);

    private static TargetDescriptor Descriptor(int pid, string token, string title = "model.nwd") => new()
    {
        SchemaVersion = TargetDescriptor.CurrentSchemaVersion,
        HostApp = "navisworks",
        HostYear = 2025,
        Pid = pid,
        Transport = "tcp",
        Capabilities = new[] { DocumentTargetPolicy.Protocol },
        TargetId = $"navis-2025-{pid}",
        NavisworksYear = 2025,
        ProcessId = pid,
        HostProduct = "Manage",
        Port = 43210,
        AuthToken = token,
        DocumentTitle = title,
        LastHeartbeatUtc = DateTimeOffset.UtcNow
    };

    [Fact]
    public void Descriptor_file_is_utf8_no_bom_and_has_protected_owner_only_acl()
    {
        var pid = Process.GetCurrentProcess().Id;
        var descriptor = Descriptor(pid, "secret-token-1");
        Assert.True(TargetDescriptorWriter.Write(_dir, descriptor));

        var path = TargetDescriptorWriter.GetPath(_dir, 2025, pid);
        Assert.True(File.Exists(path));
        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.Equal("secret-token-1", JObject.Parse(File.ReadAllText(path)).Value<string>("auth_token"));

        if (OperatingSystem.IsWindows())
            AssertOwnerOnlyProtectedDacl(path);
    }

    [Fact]
    public void Replacing_preexisting_descriptor_also_enforces_protected_owner_only_acl()
    {
        var pid = Process.GetCurrentProcess().Id;
        var path = TargetDescriptorWriter.GetPath(_dir, 2025, pid);
        File.WriteAllText(path, """{"auth_token":"legacy"}""");

        Assert.True(TargetDescriptorWriter.Write(_dir, Descriptor(pid, "upgraded-token"), requireOwnership: false));
        Assert.Equal("upgraded-token", JObject.Parse(File.ReadAllText(path)).Value<string>("auth_token"));

        if (OperatingSystem.IsWindows())
            AssertOwnerOnlyProtectedDacl(path);
    }

    [Fact]
    public async Task Concurrent_replace_retries_past_transient_file_lock()
    {
        var pid = Process.GetCurrentProcess().Id;
        var path = TargetDescriptorWriter.GetPath(_dir, 2025, pid);
        Assert.True(TargetDescriptorWriter.Write(_dir, Descriptor(pid, "tok-retry", "v1.nwd")));

        using var locked = new ManualResetEventSlim();
        // Its own thread: on a busy build machine the thread pool can take seconds to start a task.
        var blocker = Task.Factory.StartNew(() =>
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            locked.Set();
            Thread.Sleep(120);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        Assert.True(locked.Wait(2000));
        var written = TargetDescriptorWriter.Write(_dir, Descriptor(pid, "tok-retry", "v2.nwd"), requireOwnership: true);
        await blocker;

        Assert.True(written);
        Assert.Equal("v2.nwd", JObject.Parse(File.ReadAllText(path)).Value<string>("document_title"));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp-*"));
        if (OperatingSystem.IsWindows())
            AssertOwnerOnlyProtectedDacl(path);
    }

    [Theory]
    [InlineData("abc123", "abc123", true)]
    [InlineData("abc123", "abc124", false)]
    [InlineData("abc123", "abc12", false)]
    [InlineData("", "", false)]
    [InlineData("abc", "", false)]
    [InlineData(null, "abc", false)]
    [InlineData("abc", null, false)]
    [InlineData(null, null, false)]
    public void FixedTimeEquals_compares_tokens_accurately(string? expected, string? candidate, bool matches)
        => Assert.Equal(matches, TokenComparison.FixedTimeEquals(expected, candidate));

    private static void AssertOwnerOnlyProtectedDacl(string path)
    {
        const int SeFileObject = 1;
        const uint DaclSecurityInformation = 0x00000004;
        const ushort SeDaclProtected = 0x1000;
        const int AclSizeInformationClass = 2;
        const byte AccessAllowedAceType = 0;
        const byte InheritedAceFlag = 0x10;
        const uint FileAllAccess = 0x001F01FF;

        var status = GetNamedSecurityInfoW(
            path,
            SeFileObject,
            DaclSecurityInformation,
            out _,
            out _,
            out var daclPtr,
            out _,
            out var sdPtr);
        Assert.Equal(0u, status);
        Assert.NotEqual(IntPtr.Zero, sdPtr);
        Assert.NotEqual(IntPtr.Zero, daclPtr);

        try
        {
            Assert.True(GetSecurityDescriptorControl(sdPtr, out var control, out _),
                new Win32Exception(Marshal.GetLastWin32Error()).Message);
            Assert.True((control & SeDaclProtected) != 0, "Expected protected DACL (inheritance disabled).");

            Assert.True(GetAclInformation(daclPtr, out var sizeInfo, (uint)Marshal.SizeOf<AclSizeInformation>(), AclSizeInformationClass),
                new Win32Exception(Marshal.GetLastWin32Error()).Message);
            Assert.Equal(1u, sizeInfo.AceCount);

            Assert.True(GetAce(daclPtr, 0, out var acePtr),
                new Win32Exception(Marshal.GetLastWin32Error()).Message);
            Assert.Equal(AccessAllowedAceType, Marshal.ReadByte(acePtr, 0));
            Assert.Equal(0, Marshal.ReadByte(acePtr, 1) & InheritedAceFlag);
            Assert.Equal(FileAllAccess, (uint)Marshal.ReadInt32(acePtr, 4));

            var aceSidPtr = IntPtr.Add(acePtr, 8);
            WithCurrentUserSid(currentSidPtr =>
                Assert.True(EqualSid(aceSidPtr, currentSidPtr), "Expected DACL ACE SID to match current user SID."));
        }
        finally
        {
            LocalFree(sdPtr);
        }
    }

    private static void WithCurrentUserSid(Action<IntPtr> check)
    {
        const uint TokenQuery = 0x0008;
        const int TokenUser = 1;
        Assert.True(OpenProcessToken(GetCurrentProcess(), TokenQuery, out var token));
        try
        {
            GetTokenInformation(token, TokenUser, IntPtr.Zero, 0, out var length);
            Assert.True(length > 0);
            var buffer = Marshal.AllocHGlobal(length);
            try
            {
                Assert.True(GetTokenInformation(token, TokenUser, buffer, length, out _));
                check(Marshal.ReadIntPtr(buffer));
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            CloseHandle(token);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AclSizeInformation
    {
        public uint AceCount;
        public uint AclBytesInUse;
        public uint AclBytesFree;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass, IntPtr tokenInformation, int tokenInformationLength, out int returnLength);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetNamedSecurityInfoW(
        string pObjectName,
        int objectType,
        uint securityInfo,
        out IntPtr ppsidOwner,
        out IntPtr ppsidGroup,
        out IntPtr ppDacl,
        out IntPtr ppSacl,
        out IntPtr ppSecurityDescriptor);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSecurityDescriptorControl(IntPtr pSecurityDescriptor, out ushort pControl, out uint lpdwRevision);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetAclInformation(IntPtr pAcl, out AclSizeInformation pAclInformation, uint nAclInformationLength, int dwAclInformationClass);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetAce(IntPtr pAcl, uint dwAceIndex, out IntPtr pAce);

    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EqualSid(IntPtr pSid1, IntPtr pSid2);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }
}
