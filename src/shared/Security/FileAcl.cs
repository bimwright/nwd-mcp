using System;
using System.IO;
#if NETFRAMEWORK
using System.Security.AccessControl;
using System.Security.Principal;
#else
using System.ComponentModel;
using System.Runtime.InteropServices;
#endif

namespace Bimwright.Nwd.Shared.Security;

public static class FileAcl
{
    public static void RestrictToCurrentUser(string path)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));
#if NETFRAMEWORK
        var file = new FileInfo(path);
        var acl = new FileSecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("Current Windows user SID is unavailable.");
        acl.AddAccessRule(new FileSystemAccessRule(
            user,
            FileSystemRights.FullControl,
            AccessControlType.Allow));
        file.SetAccessControl(acl);
#else
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return;
        }
        RestrictWindows(path);
#endif
    }

#if !NETFRAMEWORK
    private const uint TokenQuery = 0x0008;
    private const int TokenUser = 1;
    private const int ErrorInsufficientBuffer = 122;
    private const uint SddlRevision1 = 1;
    private const int SeFileObject = 1;
    private const uint DaclSecurityInformation = 0x00000004;
    private const uint ProtectedDaclSecurityInformation = 0x80000000;

    private static void RestrictWindows(string path)
    {
        var sid = GetCurrentUserSidString();
        var sddl = $"D:P(A;;FA;;;{sid})";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, SddlRevision1, out var sdPtr, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            if (!GetSecurityDescriptorDacl(sdPtr, out var daclPresent, out var daclPtr, out _)
                || !daclPresent || daclPtr == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var status = SetNamedSecurityInfoW(
                path,
                SeFileObject,
                DaclSecurityInformation | ProtectedDaclSecurityInformation,
                IntPtr.Zero,
                IntPtr.Zero,
                daclPtr,
                IntPtr.Zero);
            if (status != 0)
                throw new Win32Exception((int)status);
        }
        finally
        {
            LocalFree(sdPtr);
        }
    }

    private static string GetCurrentUserSidString()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out var token))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            GetTokenInformation(token, TokenUser, IntPtr.Zero, 0, out var length);
            var lastError = Marshal.GetLastWin32Error();
            if (length <= 0 || lastError != ErrorInsufficientBuffer)
                throw new Win32Exception(lastError);

            var buffer = Marshal.AllocHGlobal(length);
            try
            {
                if (!GetTokenInformation(token, TokenUser, buffer, length, out _))
                    throw new Win32Exception(Marshal.GetLastWin32Error());

                var sidPtr = Marshal.ReadIntPtr(buffer);
                if (!ConvertSidToStringSidW(sidPtr, out var sidStringPtr))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                try
                {
                    return Marshal.PtrToStringUni(sidStringPtr)
                        ?? throw new InvalidOperationException("Current Windows user SID string is empty.");
                }
                finally
                {
                    LocalFree(sidStringPtr);
                }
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

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertSidToStringSidW(IntPtr pSid, out IntPtr stringSid);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor,
        uint stringSDRevision,
        out IntPtr securityDescriptor,
        out uint securityDescriptorSize);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSecurityDescriptorDacl(
        IntPtr pSecurityDescriptor,
        [MarshalAs(UnmanagedType.Bool)] out bool bDaclPresent,
        out IntPtr pDacl,
        [MarshalAs(UnmanagedType.Bool)] out bool bDaclDefaulted);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint SetNamedSecurityInfoW(
        string pObjectName,
        int objectType,
        uint securityInfo,
        IntPtr psidOwner,
        IntPtr psidGroup,
        IntPtr pDacl,
        IntPtr pSacl);
#endif
}
