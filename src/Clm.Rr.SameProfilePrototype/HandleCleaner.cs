using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Clm.Rr.SameProfilePrototype;

internal static class HandleCleaner
{
    private const uint DirectoryAttribute = 0x10;
    private const uint ReparseAttribute = 0x400;
    private const uint MountPointTag = 0xA0000003;
    private const int BufferSize = 65536;
    private const int NameOffset = 68;
    private const int EntryLimit = 100000;
    private const int DepthLimit = 128;
    private const uint ReadDirectoryAndAttributes = 0x00100081;
    private const uint ReadAttributes = 0x00100080;
    private const uint DeleteAccess = 0x00010000;
    private const uint ShareReadWrite = 3;
    private const uint OpenReparseDirectory = 0x02200000;
    private const uint RelativeOpenReparse = 0x00200020;
    private const uint CaseInsensitiveNoReparse = 0x1040;

    public static SafeFileHandle OpenProfile(string profile)
    {
        var handle = CreateFile(profile, ReadDirectoryAndAttributes, ShareReadWrite, IntPtr.Zero,
            3, OpenReparseDirectory, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error, "Could not open the guest profile.");
        }

        var verified = false;
        try
        {
            RequireDirectory(handle);
            var buffer = new StringBuilder(32768);
            var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
            if (length == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not verify the guest profile path.");
            }

            if (length >= buffer.Capacity)
            {
                throw new InvalidOperationException("The guest profile path is too long to verify.");
            }

            var resolved = buffer.ToString();
            if (!resolved.StartsWith(@"\\?\", StringComparison.Ordinal)
                || !string.Equals(Path.TrimEndingDirectorySeparator(resolved[4..]),
                    profile, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The guest profile resolves to an unexpected location.");
            }

            verified = true;
            return handle;
        }
        finally
        {
            if (!verified)
            {
                handle.Dispose();
            }
        }
    }

    public static void Inspect(SafeFileHandle root, string[] components)
    {
        VisitTarget(root, components, delete: false);
    }

    public static void Empty(SafeFileHandle root, string[] components)
    {
        VisitTarget(root, components, delete: true);
    }

    public static SafeFileHandle? OpenDirectory(SafeFileHandle root, string[] components)
    {
        SafeFileHandle? owned = null;
        try
        {
            foreach (var component in components)
            {
                var next = OpenRelative(owned ?? root, component, delete: false, missingAllowed: true);
                if (next is null)
                {
                    owned?.Dispose();
                    return null;
                }

                owned?.Dispose();
                owned = next;
                RequireDirectory(owned);
            }

            var result = owned;
            owned = null;
            return result;
        }
        finally
        {
            owned?.Dispose();
        }
    }

    public static string? ReadText(SafeFileHandle directory, string name)
    {
        var file = OpenRelative(directory, name, delete: false, missingAllowed: true);
        if (file is null)
        {
            return null;
        }

        using (file)
        {
            var attributes = GetAttributes(file);
            if ((attributes & (ReparseAttribute | DirectoryAttribute)) != 0)
            {
                throw new InvalidOperationException($"Firefox {name} is a link or is not a file.");
            }

            using var stream = new FileStream(file, FileAccess.Read);
            if (stream.Length > 1024 * 1024)
            {
                throw new InvalidOperationException($"Firefox {name} is too large to inspect.");
            }
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
            var buffer = new char[1024 * 1024 + 1];
            var count = 0;
            while (count < buffer.Length)
            {
                var read = reader.Read(buffer, count, buffer.Length - count);
                if (read == 0)
                {
                    return new string(buffer, 0, count);
                }
                count += read;
            }
            throw new InvalidOperationException($"Firefox {name} is too large to inspect.");
        }
    }

    public static string[] DirectoryNames(SafeFileHandle directory, Func<string, bool> include)
    {
        var names = new List<string>();
        foreach (var entry in ReadNames(directory))
        {
            if (!include(entry.Name) || (entry.Attributes & (DirectoryAttribute | ReparseAttribute)) == 0)
            {
                continue;
            }

            using var child = OpenRelative(directory, entry.Name, delete: false, missingAllowed: false)
                ?? throw new InvalidOperationException("A Firefox profile directory disappeared.");
            RequireDirectory(child);
            names.Add(entry.Name);
        }
        return names.ToArray();
    }

    public static void FirefoxPasswordFiles(SafeFileHandle directory, bool delete, bool requireEmpty)
    {
        foreach (var entry in ReadNames(directory))
        {
            if (!IsFirefoxPasswordFile(entry.Name))
            {
                continue;
            }
            if (requireEmpty)
            {
                throw new InvalidOperationException("A Firefox password file remains after cleanup.");
            }

            using var file = OpenRelative(directory, entry.Name, delete, missingAllowed: false)
                ?? throw new InvalidOperationException("A Firefox password file disappeared.");
            var attributes = GetAttributes(file);
            if ((attributes & (ReparseAttribute | DirectoryAttribute)) != 0)
            {
                throw new InvalidOperationException("A Firefox password file is a link or is not a file.");
            }
            if (delete)
            {
                byte disposition = 1;
                if (!SetFileInformationByHandle(file, 4, ref disposition, sizeof(byte)))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not delete a Firefox password file.");
                }
            }
        }
    }

    private static bool IsFirefoxPasswordFile(string name)
    {
        return name.Equals("logins.json", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("logins.json.", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("logins.json-", StringComparison.OrdinalIgnoreCase)
            || name.Equals("logins-backup.json", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("logins-backup.json.", StringComparison.OrdinalIgnoreCase)
            || name.Equals("signons.sqlite", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("signons.sqlite-", StringComparison.OrdinalIgnoreCase)
            || name.Equals("signons.txt", StringComparison.OrdinalIgnoreCase)
            || name.Equals("signons2.txt", StringComparison.OrdinalIgnoreCase)
            || name.Equals("signons3.txt", StringComparison.OrdinalIgnoreCase);
    }

    private static void VisitTarget(SafeFileHandle root, string[] components, bool delete)
    {
        var opened = new List<SafeFileHandle>();
        try
        {
            var current = root;
            foreach (var component in components)
            {
                var next = OpenRelative(current, component, delete: false, missingAllowed: true);
                if (next is null)
                {
                    return;
                }

                opened.Add(next);
                RequireDirectory(next);
                current = next;
            }

            var remaining = EntryLimit;
            var documentsRoot = components.Length == 1
                && components[0].Equals("Documents", StringComparison.OrdinalIgnoreCase);
            VisitDirectory(current, delete, 0, ref remaining, documentsRoot);
        }
        finally
        {
            for (var index = opened.Count - 1; index >= 0; index--)
            {
                opened[index].Dispose();
            }
        }
    }

    private static void VisitDirectory(SafeFileHandle directory, bool delete, int depth, ref int remaining,
        bool documentsRoot)
    {
        if (depth >= DepthLimit)
        {
            throw new InvalidOperationException("A cleanup folder is nested too deeply.");
        }

        var entries = ReadNames(directory);
        foreach (var entry in entries)
        {
            if (--remaining < 0)
            {
                throw new InvalidOperationException("A cleanup folder contains too many entries.");
            }

            if (documentsRoot && IsCompatibilityJunction(directory, entry))
            {
                continue;
            }

            using var child = OpenRelative(directory, entry.Name, delete, missingAllowed: false)
                ?? throw new InvalidOperationException("A cleanup entry disappeared.");
            var attributes = GetAttributes(child);
            if ((attributes & ReparseAttribute) != 0)
            {
                throw new InvalidOperationException("A cleanup location contains a link or reparse point. No link was followed.");
            }

            if ((attributes & DirectoryAttribute) != 0)
            {
                VisitDirectory(child, delete, depth + 1, ref remaining, documentsRoot: false);
            }

            if (delete)
            {
                byte disposition = 1;
                if (!SetFileInformationByHandle(child, 4, ref disposition, sizeof(byte)))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not delete a cleanup entry.");
                }
            }
        }
    }

    private static bool IsCompatibilityJunction(SafeFileHandle directory, DirectoryEntry entry)
    {
        if ((entry.Attributes & ReparseAttribute) == 0
            || !(entry.Name.Equals("My Music", StringComparison.OrdinalIgnoreCase)
                || entry.Name.Equals("My Pictures", StringComparison.OrdinalIgnoreCase)
                || entry.Name.Equals("My Videos", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        using var link = OpenRelative(directory, entry.Name, delete: false, missingAllowed: false, metadataOnly: true)
            ?? throw new InvalidOperationException("A compatibility junction disappeared.");
        var info = GetAttributeInfo(link);
        return (info.Attributes & (DirectoryAttribute | ReparseAttribute)) == (DirectoryAttribute | ReparseAttribute)
            && info.ReparseTag == MountPointTag;
    }

    private static List<DirectoryEntry> ReadNames(SafeFileHandle directory)
    {
        var names = new List<DirectoryEntry>();
        var buffer = Marshal.AllocHGlobal(BufferSize);
        try
        {
            var informationClass = 15;
            while (true)
            {
                if (!GetFileInformationByHandleEx(directory, informationClass, buffer, BufferSize))
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error == 18)
                    {
                        return names;
                    }

                    throw new Win32Exception(error, "Could not enumerate a cleanup folder.");
                }

                informationClass = 14;
                var offset = 0;
                while (true)
                {
                    if (offset > BufferSize - NameOffset)
                    {
                        throw new InvalidDataException("Windows returned an invalid directory listing.");
                    }

                    var next = Marshal.ReadInt32(buffer, offset);
                    // FILE_FULL_DIR_INFO has its name length at offset 60 and name at offset 68.
                    var length = Marshal.ReadInt32(buffer, offset + 60);
                    if (length <= 0 || (length & 1) != 0 || length > BufferSize - offset - NameOffset)
                    {
                        throw new InvalidDataException("Windows returned an invalid directory entry.");
                    }

                    var name = Marshal.PtrToStringUni(IntPtr.Add(buffer, offset + NameOffset), length / 2)
                        ?? throw new InvalidDataException("Windows returned an empty directory entry.");
                    if (name is not "." and not "..")
                    {
                        if (name.IndexOfAny(['\\', '/', ':', '\0']) >= 0)
                        {
                            throw new InvalidDataException("Windows returned an invalid cleanup name.");
                        }

                        var attributes = unchecked((uint)Marshal.ReadInt32(buffer, offset + 56));
                        names.Add(new DirectoryEntry(name, attributes));
                        if (names.Count > EntryLimit)
                        {
                            throw new InvalidOperationException("A cleanup folder contains too many entries.");
                        }
                    }

                    if (next == 0)
                    {
                        break;
                    }

                    if (next < NameOffset + length || (next & 7) != 0
                        || next > BufferSize - offset - NameOffset)
                    {
                        throw new InvalidDataException("Windows returned an invalid directory offset.");
                    }

                    offset += next;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static SafeFileHandle? OpenRelative(SafeFileHandle directory, string name, bool delete, bool missingAllowed,
        bool metadataOnly = false)
    {
        if (string.IsNullOrEmpty(name) || name is "." or ".." || name.IndexOfAny(['\\', '/', ':', '\0']) >= 0)
        {
            throw new ArgumentException("The cleanup path contains an invalid component.");
        }

        var text = Marshal.StringToHGlobalUni(name);
        try
        {
            var namePointer = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
            try
            {
                var value = new UnicodeString
                {
                    Length = checked((ushort)(name.Length * 2)),
                    MaximumLength = checked((ushort)((name.Length + 1) * 2)),
                    Buffer = text
                };
                Marshal.StructureToPtr(value, namePointer, false);
                var acquired = false;
                try
                {
                    directory.DangerousAddRef(ref acquired);
                    var attributes = new ObjectAttributes
                    {
                        Length = Marshal.SizeOf<ObjectAttributes>(),
                        RootDirectory = directory.DangerousGetHandle(),
                        ObjectName = namePointer,
                        Attributes = CaseInsensitiveNoReparse
                    };
                    var access = (metadataOnly ? ReadAttributes : ReadDirectoryAndAttributes)
                        | (delete ? DeleteAccess : 0u);
                    var status = NtCreateFile(out var file, access, ref attributes, out _, IntPtr.Zero,
                        0, ShareReadWrite, 1, RelativeOpenReparse, IntPtr.Zero, 0);
                    if (status != 0)
                    {
                        file?.Dispose();
                        var code = unchecked((uint)status);
                        if (missingAllowed && code is 0xC0000034 or 0xC000003A or 0xC000000F)
                        {
                            return null;
                        }

                        throw new InvalidOperationException($"Could not open a cleanup entry (Windows status 0x{code:X8}).");
                    }

                    return file;
                }
                finally
                {
                    if (acquired)
                    {
                        directory.DangerousRelease();
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(namePointer);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(text);
        }
    }

    private static void RequireDirectory(SafeFileHandle handle)
    {
        var attributes = GetAttributes(handle);
        if ((attributes & ReparseAttribute) != 0 || (attributes & DirectoryAttribute) == 0)
        {
            throw new InvalidOperationException("A cleanup location is a link or is not a directory.");
        }
    }

    private static uint GetAttributes(SafeFileHandle handle)
    {
        return GetAttributeInfo(handle).Attributes;
    }

    private static AttributeTag GetAttributeInfo(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandleEx(handle, 9, out var information, Marshal.SizeOf<AttributeTag>()))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not inspect a cleanup entry.");
        }

        return information;
    }

    private readonly record struct DirectoryEntry(string Name, uint Attributes);

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public int Length;
        public IntPtr RootDirectory;
        public IntPtr ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor;
        public IntPtr SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public IntPtr Status;
        public IntPtr Information;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTag
    {
        public uint Attributes;
        public uint ReparseTag;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint length, uint flags);

    [DllImport("ntdll.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtCreateFile(out SafeFileHandle file, uint access, ref ObjectAttributes attributes,
        out IoStatusBlock status, IntPtr allocationSize, uint fileAttributes, uint shareAccess, uint disposition,
        uint options, IntPtr eaBuffer, uint eaLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass,
        IntPtr information, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass,
        out AttributeTag information, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass,
        ref byte information, int size);
}
