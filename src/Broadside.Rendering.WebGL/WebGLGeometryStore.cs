using System.Runtime.Versioning;

namespace Broadside.Rendering.WebGL;

/// <summary>Cached geometry in GPU buffers of the page's one WebGL context (<c>broadside-webgl.js</c>), shared by every renderer.</summary>
[SupportedOSPlatform("browser")]
internal sealed class WebGLGeometryStore : IGeometryStore
{
    /// <summary>Gets the geometry cache of the page's WebGL context.</summary>
    public static GeometryCache Cache { get; } = new(new WebGLGeometryStore());

    public void Create(int id, int bytes) => WebGLInterop.CreateGeometry(id, bytes);

    public void Write(int id, int offset, Span<byte> data) => WebGLInterop.WriteGeometry(id, offset, data);

    public void Release(int id) => WebGLInterop.ReleaseGeometry(id);
}
