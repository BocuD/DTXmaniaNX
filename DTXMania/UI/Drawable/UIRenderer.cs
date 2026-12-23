using System.Drawing;
using System.Numerics;
using DTXMania.Core;
using DTXMania.Core.Framework;
using DTXMania.UI.Text;
using Hexa.NET.ImGui;

namespace DTXMania.UI.Drawable;

public enum BlendMode
{
    Alpha,
    Additive
}

public abstract class BaseTexture : IDisposable
{
    public static BaseTexture None { get; } = new NoneTexture();
    public static BaseTexture White => white ??= CreateSolidColor(Color4.White);
    private static BaseTexture? white;
    public static BaseTextureFactory Factory { get; set; }
    public static IUiTextRenderer SkiaTextRenderer { get; set; }
    
    public bool notFound = false;

    public abstract int Width { get; }
    public abstract int Height { get; }
    public abstract string name { get; }
    
    public BlendMode blendMode = BlendMode.Alpha;
    
    public bool blackIsTransparency = false;

    public static BaseTexture LoadFromPath(string texturePath)
    {
        return EnsureFactoryConfigured().LoadFromPath(texturePath);
    }

    public static BaseTexture LoadFromMemory(ReadOnlySpan<byte> rgbaPixels, int width, int height, string name = "Texture")
    {
        return EnsureFactoryConfigured().LoadFromMemory(rgbaPixels, width, height, name);
    }

    public static BaseTexture CreateEmpty(int width, int height, string name = "DynamicTexture")
    {
        return EnsureFactoryConfigured().CreateEmpty(width, height, name);
    }
    
    public static BaseTexture CreateSolidColor(Color4 color)
    {
        return EnsureFactoryConfigured().CreateSolidColor(color);
    }

    public static void ForgetFileTextures()
    {
        EnsureFactoryConfigured().ForgetFileTextures();
    }

    //stubs for non recreated Device based render code
    private Matrix4x4 scaleMatrix => UICanvas.toWindow;
    
    public void tDraw2D(float x, float y) => tDraw2D(scaleMatrix, x, y);

    public void tDraw2D(Matrix4x4 origin, float x, float y)
    {
        tDraw2DMatrix(Matrix4x4.CreateTranslation(x, y, 0) * origin);
    }
    
    public void tDraw2D(float x, float y, Color4 color) => tDraw2D(scaleMatrix, x, y, color);

    public void tDraw2D(Matrix4x4 origin, float x, float y, Color4 color)
    {
        tDraw2DMatrix(Matrix4x4.CreateTranslation(x, y, 0) * origin, new Vector2(Width, Height), new RectangleF(0, 0, Width, Height), color);
    }
    
    public void tDraw2D(float x, float y, RectangleF clipRect) => tDraw2D(scaleMatrix, x, y, clipRect);

    public void tDraw2D(Matrix4x4 origin, float x, float y, RectangleF clipRect)
    {
        tDraw2DMatrix(Matrix4x4.CreateTranslation(x, y, 0) * origin, new Vector2(clipRect.Width, clipRect.Height), clipRect);
    }
    
    public void tDraw2D(float x, float y, RectangleF clipRect, Color4 color) => tDraw2D(scaleMatrix, x, y, clipRect, color);

    public void tDraw2D(Matrix4x4 origin, float x, float y, RectangleF clipRect, Color4 color)
    {
        tDraw2DMatrix(Matrix4x4.CreateTranslation(x, y, 0) * origin, new Vector2(clipRect.Width, clipRect.Height), clipRect, color);
    }
    
    public void tDraw2D(float x, float y, RectangleF clipRect, Color4 color, Vector2 size) => tDraw2D(scaleMatrix, x, y, clipRect, color, size);

    public void tDraw2D(Matrix4x4 origin, float x, float y, RectangleF clipRect, Color4 color, Vector2 size)
    {
        tDraw2DMatrix(Matrix4x4.CreateTranslation(x, y, 0) * origin, size, clipRect, color);
    }
    
    public void tDraw2DMatrix(Matrix4x4 transformMatrix)
    {
        tDraw2DMatrix(transformMatrix, new Vector2(Width, Height), new RectangleF(0, 0, Width, Height), Color4.White);
    }
    
    public void tDraw2DMatrix(Matrix4x4 transformMatrix, Color4 col)
    {
        tDraw2DMatrix(transformMatrix, new Vector2(Width, Height), new RectangleF(0, 0, Width, Height), col);
    }

    public void tDraw2DMatrix(Matrix4x4 transformMatrix, Vector2 size)
    {
        tDraw2DMatrix(transformMatrix, size, new RectangleF(0, 0, Width, Height), Color4.White);
    }
    
    public void tDraw2DMatrix(Matrix4x4 transformMatrix, RectangleF clipRect, Color4 col)
    {
        tDraw2DMatrix(transformMatrix, new Vector2(Width, Height), clipRect, col);
    }
    
    public void tDraw2DMatrix(Matrix4x4 transformMatrix, Vector2 size, RectangleF clipRect)
    {
        tDraw2DMatrix(transformMatrix, size, clipRect, Color4.White);
    }
    
    public abstract void UpdateRgba32(ReadOnlySpan<byte> rgbaPixels, int width, int height, int dstX = 0, int dstY = 0);
    public virtual void UpdateRgba32Streaming(ReadOnlySpan<byte> rgbaPixels, int width, int height)
        => UpdateRgba32(rgbaPixels, width, height);

    //for images drawn much smaller than they are, which shimmer when they move otherwise
    public virtual void GenerateMipmaps()
    {
    }

    public abstract void tDraw2DMatrix(Matrix4x4 transformMatrix, Vector2 size, RectangleF clipRect, Color4 color);
    public abstract void tDraw2DMatrixSliced(Matrix4x4 transformMatrix, Vector2 size, RectangleF clipRect, Color4 color, RectangleF sliceRect);

    public abstract bool IsValid();

    public abstract ImTextureID? GetImTextureID();
    
    public virtual void Dispose()
    {
    }

    private static BaseTextureFactory EnsureFactoryConfigured()
    {
        if (Factory == null)
        {
            throw new InvalidOperationException("BaseTexture factory is not configured.");
        }

        return Factory;
    }
}

public sealed class NoneTexture : BaseTexture
{
    public override int Width => 0;
    public override int Height => 0;
    public override string name => "None";

    public override void tDraw2DMatrix(Matrix4x4 transformMatrix, Vector2 size, RectangleF clipRect, Color4 color)
    {
    }

    public override void tDraw2DMatrixSliced(Matrix4x4 transformMatrix, Vector2 size, RectangleF clipRect, Color4 color, RectangleF sliceRect)
    {
    }

    public override void UpdateRgba32(ReadOnlySpan<byte> rgbaPixels, int width, int height, int dstX = 0, int dstY = 0)
    {
    }

    public override bool IsValid()
    {
        return false;
    }

    public override ImTextureID? GetImTextureID()
    {
        return null;
    }
}

public abstract class BaseTextureFactory
{
    public abstract BaseTexture LoadFromPath(string texturePath);
    public abstract BaseTexture LoadFromMemory(ReadOnlySpan<byte> rgbaPixels, int width, int height, string name = "Texture");
    public abstract BaseTexture CreateEmpty(int width, int height, string name = "DynamicTexture");
    public abstract BaseTexture CreateSolidColor(Color4 color);
    public abstract void ForgetFileTextures();
}
