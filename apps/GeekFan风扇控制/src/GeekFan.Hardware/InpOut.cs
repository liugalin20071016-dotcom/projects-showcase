using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace GeekFan.Hardware;

/// <summary>
/// Port I/O through the InpOutx64 driver. The DLL is loaded only from the application directory
/// and only if its SHA-256 matches the pinned build that ships with ThinkBook Toolkit.
/// </summary>
internal static class InpOut
{
    private const string LibraryName = "InpOutx64.dll";
    public const string ExpectedSha256 = "5F27ED4D5CD58A1EE23DEEB802E09E73F3A1D884CE2135F6E827F67B171269E7";
    private static readonly object Sync = new();
    private static nint _handle;

    static InpOut() => NativeLibrary.SetDllImportResolver(typeof(InpOut).Assembly, Resolve);

    public static byte Read(ushort port) => (byte)(Inp32((short)port) & 0xFF);

    public static void Write(ushort port, byte value) => Out32((short)port, value);

    private static nint Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!libraryName.Equals(LibraryName, StringComparison.OrdinalIgnoreCase))
            return IntPtr.Zero;
        lock (Sync)
        {
            if (_handle != IntPtr.Zero)
                return _handle;
            var path = Path.Combine(AppContext.BaseDirectory, LibraryName);
            if (!File.Exists(path))
                throw new DllNotFoundException($"缺少 {LibraryName}。");
            using (var stream = File.OpenRead(path))
            {
                var hash = Convert.ToHexString(SHA256.HashData(stream));
                if (!hash.Equals(ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"{LibraryName} 的哈希不在白名单内，拒绝加载。");
            }
            _handle = NativeLibrary.Load(path);
            return _handle;
        }
    }

    [DllImport(LibraryName)]
    private static extern short Inp32(short portAddress);

    [DllImport(LibraryName)]
    private static extern void Out32(short portAddress, short data);
}
