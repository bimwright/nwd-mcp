using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Bimwright.Nwd.Shared.Files;

public readonly struct LocalModelFileCheck
{
    public LocalModelFileCheck(bool ok, string fullPath, string code, string message)
    {
        Ok = ok;
        FullPath = fullPath ?? "";
        Code = code ?? "";
        Message = message ?? "";
    }

    public bool Ok { get; }
    public string FullPath { get; }
    public string Code { get; }
    public string Message { get; }
}

/// <summary>
/// Host-free path validation for local Navisworks model files opened or imported by path
/// (rvt-mcp ExportPathPolicy parity): rejects UNC/device/extended paths, control chars,
/// wildcards, ADS syntax, relative paths, invalid trailing punctuation, and symlink/junction
/// reparse points (including dangling links) before checking <see cref="File.Exists"/>.
/// </summary>
public static class LocalModelFile
{
    private const uint FileAttributeReparsePoint = 0x00000400;
    private const uint IoReparseTagMountPoint = 0xA0000003;
    private const uint IoReparseTagSymlink = 0xA000000C;
    private const uint IoReparseTagCloud = 0x9000001A;
    private const uint IoReparseTagCloudSubtypeMask = 0x0000F000;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;

    /// <summary>DOCUMENT_MODIFIED message of open_file. Agents call nwd_open_file, so it names the MCP parameter
    /// (discardChanges), not the wire key; the argument guard refuses discard_changes.</summary>
    public const string UnsavedChangesMessage = "the current file has unsaved changes. Save them in Navisworks, or call nwd_open_file with discardChanges=true to discard them.";

    // D3 (owner decision pending; provisional): Navisworks native types, the "Supported CAD File Formats" table and
    // the laser-scan readers of the Navisworks 2025 help, minus .txt and .asc. Navisworks reads those two as ASCII
    // laser scans, and a plain text file left a dialog open with the call waiting 300 s.
    private const string NativeTypes = ".nwd, .nwf, .nwc";
    private static readonly string[] OtherModelTypes =
    {
        ".3dm", ".3ds", ".asm", ".catpart", ".catproduct", ".cgr", ".dgn", ".dlv3", ".dri", ".dwf", ".dwfx", ".dwg",
        ".dxf", ".exp", ".fbx", ".g", ".iam", ".ifc", ".ige", ".iges", ".igs", ".ipj", ".ipt", ".jt", ".model", ".neu",
        ".obj", ".pdf", ".prj", ".prp", ".prt", ".prw", ".pts", ".ptx", ".rcp", ".rcs", ".rfa", ".rte", ".rvm", ".rvt",
        ".sab", ".sat", ".session", ".skp", ".sldasm", ".sldprt", ".smb", ".smt", ".ste", ".step", ".stl", ".stla",
        ".stlb", ".stp", ".stpz", ".vue", ".w2d", ".x_b", ".x_t", ".xmt_txt"
    };
    private static readonly HashSet<string> ModelTypes = new HashSet<string>(
        new[] { ".nwd", ".nwf", ".nwc" }.Concat(OtherModelTypes), StringComparer.OrdinalIgnoreCase);
    private static readonly string AcceptedTypes =
        "Accepted: " + NativeTypes + ", and the CAD and scan types Navisworks reads: " + string.Join(", ", OtherModelTypes) + ".";

    private static readonly char[] DisallowedPathChars = { '*', '?', '"', '<', '>', '|' };
    private static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

    public static LocalModelFileCheck Check(string? path)
    {
        if (path == null || path.Trim().Length == 0)
            return new LocalModelFileCheck(false, "", "INVALID_ARGUMENT", "path is required");

        for (var i = 0; i < path.Length; i++)
        {
            if (path[i] < 0x20)
                return new LocalModelFileCheck(false, "", "INVALID_ARGUMENT", "path contains invalid path characters");
        }

        var trimmed = path.Trim();

        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
            return new LocalModelFileCheck(false, "", "INVALID_ARGUMENT", "path must be on a local drive; network (UNC) and device paths are not allowed");

        if (ContainsDisallowedPathChars(trimmed))
            return new LocalModelFileCheck(false, "", "INVALID_ARGUMENT", "path contains invalid path characters");

        if (trimmed.Length < 3 || !IsAsciiLetter(trimmed[0]) || trimmed[1] != ':' || (trimmed[2] != '\\' && trimmed[2] != '/'))
            return new LocalModelFileCheck(false, "", "INVALID_ARGUMENT", "path must be an absolute drive-rooted local path");

        if (trimmed.IndexOf(':', 2) >= 0)
            return new LocalModelFileCheck(false, "", "INVALID_ARGUMENT", "path cannot contain alternate data stream syntax (':')");

        if (trimmed.EndsWith(".", StringComparison.Ordinal)
            || trimmed.EndsWith("\\", StringComparison.Ordinal)
            || trimmed.EndsWith("/", StringComparison.Ordinal))
        {
            return new LocalModelFileCheck(false, "", "INVALID_ARGUMENT", "path must name a valid file (cannot end with a dot or path separator)");
        }

        string full;
        try
        {
            full = Path.GetFullPath(trimmed);
        }
        catch (Exception)
        {
            return new LocalModelFileCheck(false, "", "INVALID_ARGUMENT", "path is not a valid file path");
        }

        if (full.Length < 3 || !IsAsciiLetter(full[0]) || full[1] != ':' || full[2] != '\\')
            return new LocalModelFileCheck(false, "", "INVALID_ARGUMENT", "path must resolve to an absolute local drive path");

        var fileName = Path.GetFileName(full);
        if (fileName == null || fileName.Trim().Length == 0 || fileName == "." || fileName == "..")
            return new LocalModelFileCheck(false, "", "INVALID_ARGUMENT", "path must include a valid file name");

        var reparseError = CheckReparsePoints(full);
        if (reparseError != null)
            return new LocalModelFileCheck(false, "", "INVALID_ARGUMENT", reparseError);

        if (!File.Exists(full))
            return new LocalModelFileCheck(false, full, "FILE_NOT_FOUND", "file not found");

        return new LocalModelFileCheck(true, full, "", "");
    }

    /// <summary>
    /// <see cref="Check"/> plus what can be told about the content before Navisworks reads it. An empty file
    /// cannot be a model, and a file Navisworks cannot read can leave a host dialog open while the call waits
    /// out its timeout. Used by open_file and import_model.
    /// </summary>
    public static LocalModelFileCheck CheckModel(string? path)
    {
        var check = Check(path);
        if (!check.Ok)
            return check;

        var extension = Path.GetExtension(check.FullPath);
        if (extension.Length == 0)
            return new LocalModelFileCheck(false, check.FullPath, "INVALID_ARGUMENT", $"'{Path.GetFileName(check.FullPath)}' has no file extension. {AcceptedTypes}");
        if (extension.Equals(".txt", StringComparison.OrdinalIgnoreCase) || extension.Equals(".asc", StringComparison.OrdinalIgnoreCase))
            return new LocalModelFileCheck(false, check.FullPath, "INVALID_ARGUMENT",
                $"'{extension.ToLowerInvariant()}' files are refused: Navisworks reads .txt and .asc as ASCII laser scans and can leave a dialog open on other text. Open scan files in Navisworks itself. {AcceptedTypes}");
        if (!ModelTypes.Contains(extension))
            return new LocalModelFileCheck(false, check.FullPath, "INVALID_ARGUMENT", $"'{extension.ToLowerInvariant()}' is not a file type Navisworks opens. {AcceptedTypes}");

        long length;
        try
        {
            length = new FileInfo(check.FullPath).Length;
        }
        catch (Exception)
        {
            return new LocalModelFileCheck(false, check.FullPath, "INVALID_ARGUMENT", "file could not be read");
        }

        if (length == 0)
            return new LocalModelFileCheck(false, check.FullPath, "INVALID_ARGUMENT", "file is empty (0 bytes), so it is not a model Navisworks can read.");

        return check;
    }

    /// <summary>
    /// Returns true only for Windows Cloud Files placeholder tags (IO_REPARSE_TAG_CLOUD..CLOUD_F:
    /// 0x9000001A..0x9000F01A), excluding other 0x9000xxxx tags such as WCI or ProjFS.
    /// </summary>
    internal static bool IsCloudPlaceholderReparseTag(uint tag)
        => (tag & ~IoReparseTagCloudSubtypeMask) == IoReparseTagCloud;

    private static bool IsAsciiLetter(char ch)
        => (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z');

    private static bool ContainsDisallowedPathChars(string path)
    {
        for (var i = 0; i < path.Length; i++)
        {
            var ch = path[i];
            if (ch < 0x20)
                return true;
            for (var j = 0; j < DisallowedPathChars.Length; j++)
            {
                if (ch == DisallowedPathChars[j])
                    return true;
            }
        }
        return false;
    }

    private static string TrimTrailingSeparators(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath) ?? string.Empty;
        var trimmed = fullPath.TrimEnd('\\', '/');
        if (trimmed.Length < root.Length)
            return root;
        return trimmed;
    }

    /// <summary>
    /// Walks every segment from <paramref name="canonical"/> up to (excluding) the drive root
    /// using FindFirstFileW directly. Calling FindFirstFileW without File.Exists/Directory.Exists
    /// catches dangling symlinks/junctions and fails closed on access-denied or unexpected Win32 errors.
    /// </summary>
    private static string? CheckReparsePoints(string canonical)
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT)
            return null;

        var driveRoot = TrimTrailingSeparators(Path.GetPathRoot(canonical) ?? string.Empty);
        var current = TrimTrailingSeparators(canonical);

        while (current.Length > 0
            && !string.Equals(current, driveRoot, StringComparison.OrdinalIgnoreCase)
            && current.Length > driveRoot.Length)
        {
            var handle = FindFirstFileW(current, out var data);
            if (handle == InvalidHandleValue)
            {
                var err = Marshal.GetLastWin32Error();
                if (err != ErrorFileNotFound && err != ErrorPathNotFound)
                    return "path could not be verified because access to a parent directory was denied or failed";
            }
            else
            {
                FindClose(handle);
                if ((data.dwFileAttributes & FileAttributeReparsePoint) != 0)
                {
                    var tag = data.dwReserved0;
                    if (tag == IoReparseTagSymlink || tag == IoReparseTagMountPoint)
                        return "path cannot target or traverse a symbolic link or directory junction";

                    if (!IsCloudPlaceholderReparseTag(tag))
                        return "path cannot target or traverse an unsupported reparse point";
                }
            }

            var parent = Path.GetDirectoryName(current);
            if (parent == null || parent.Length == 0 || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                break;
            current = TrimTrailingSeparators(parent);
        }

        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WIN32_FIND_DATAW
    {
        public uint dwFileAttributes;
        public FILETIME ftCreationTime;
        public FILETIME ftLastAccessTime;
        public FILETIME ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint dwReserved0;
        public uint dwReserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string cFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string cAlternateFileName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFileW(string lpFileName, out WIN32_FIND_DATAW lpFindFileData);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr hFindFile);
}
