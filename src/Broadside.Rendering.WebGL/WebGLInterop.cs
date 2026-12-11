using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

namespace Broadside.Rendering.WebGL;

/// <summary>The calls into <c>wwwroot/broadside-webgl.js</c>, the backend's only JavaScript (no dependencies).</summary>
[SupportedOSPlatform("browser")]
internal static partial class WebGLInterop
{
    public const string Module = "broadside-webgl";

    [JSImport("initialize", Module)]
    public static partial string Initialize();

    [JSImport("getMaxTextureSize", Module)]
    public static partial int GetMaxTextureSize();

    [JSImport("getCanvas", Module)]
    public static partial JSObject GetCanvas();

    [JSImport("upload", Module)]
    public static partial void Upload(int id, int width, int height, int format, [JSMarshalAs<JSType.MemoryView>] Span<byte> pixels, bool interpolate);

    [JSImport("beginBitmap", Module)]
    public static partial void BeginBitmap(int key, [JSMarshalAs<JSType.MemoryView>] Span<byte> data);

    [JSImport("waitBitmap", Module)]
    [return: JSMarshalAs<JSType.Promise<JSType.String>>]
    public static partial Task<string> WaitBitmap(int key);

    [JSImport("dropBitmap", Module)]
    public static partial void DropBitmap(int key);

    [JSImport("uploadBitmap", Module)]
    public static partial bool UploadBitmap(int id, int key, bool interpolate);

    [JSImport("release", Module)]
    public static partial void Release(int id);

    [JSImport("readLast", Module)]
    public static partial void ReadLast(int width, int height, [JSMarshalAs<JSType.MemoryView>] Span<byte> target);

    [JSImport("beginStream", Module)]
    public static partial void BeginStream(int bytes);

    [JSImport("writeStream", Module)]
    public static partial void WriteStream(int offset, [JSMarshalAs<JSType.MemoryView>] Span<byte> data);

    [JSImport("createGeometry", Module)]
    public static partial void CreateGeometry(int id, int bytes);

    [JSImport("writeGeometry", Module)]
    public static partial void WriteGeometry(int id, int offset, [JSMarshalAs<JSType.MemoryView>] Span<byte> data);

    [JSImport("releaseGeometry", Module)]
    public static partial void ReleaseGeometry(int id);

    /// <summary>Draws the commands over the geometry streamed by <see cref="BeginStream"/> and <see cref="WriteStream"/>.</summary>
    [JSImport("render", Module)]
    public static partial void Render(
        int width,
        int height,
        double red,
        double green,
        double blue,
        double alpha,
        [JSMarshalAs<JSType.MemoryView>] Span<byte> textured,
        [JSMarshalAs<JSType.MemoryView>] Span<int> commands,
        [JSMarshalAs<JSType.MemoryView>] Span<byte> target);
}
