using System.Drawing;
using System.Numerics;
using DTXMania.Core.Framework;
using DTXMania.UI.Drawable;
using DTXMania.UI.Inspector;
using DTXMania.UI.Skin;
using Hexa.NET.ImGui;
using Newtonsoft.Json;

namespace DTXMania.Core.Video;

public class UINewVideoRenderer : UIDrawable
{
    public VideoPlayerController Controller { get; } = new();

    [Themable] public ImageFit fit = ImageFit.Stretch;

    //tint and opacity applied to the drawn frame, so callers can fade a video the way they would an image
    [Themable] public Color4 color = Color4.White;

    //with a video set it loads itself; leave it empty and call LoadVideo for a per-song one
    [Themable] public SkinResource video;

    [JsonIgnore] private string? _lastVideoLoadAttempt;

    [AddChildMenu("Video/Video Player")]
    public static UINewVideoRenderer CreateAsync()
    {
        return new UINewVideoRenderer();
    }

    [AddChildMenu("Video/Video Player (Software)")]
    public static UINewVideoRenderer CreateSoftware()
    {
        return new UINewVideoRenderer { Controller = { UseSoftwareDecoder = true } };
    }

    //an image showing a video the stage plays, eg: the chart's video on the performance stage
    [AddChildMenu("Video/Linked Video")]
    public static UIImage CreateLinked() => new()
    {
        name = "Video",
        imageSource = ImageSource.Dynamic,
        dynamicSource = "Video.Frame",
        fit = ImageFit.Contain
    };

    public UINewVideoRenderer()
    {
        //a placeholder box until a frame states the real one
        size = UISize.Auto(new Vector2(640, 480));
    }

    public bool LoadVideo(string path)
    {
        if (!CDTXMania.ConfigIni.bAVIEnabled) return false;

        if (Controller.TryLoadVideo(path) && Controller.CurrentFrame.IsValid)
        {
            size.SetContent(new Vector2(Controller.CurrentFrame.Texture.Width, Controller.CurrentFrame.Texture.Height));
            return true;
        }

        return false;
    }

    //LoadVideo for a video already opened by VideoPlayerController.Prepare
    public void AdoptVideo(VideoPlayerController.PreparedVideo prepared)
    {
        Controller.Adopt(prepared);
        if (Controller.CurrentFrame.IsValid)
        {
            size.SetContent(new Vector2(Controller.CurrentFrame.Texture.Width, Controller.CurrentFrame.Texture.Height));
        }
    }

    public override void OnDeserialize()
    {
        base.OnDeserialize();
        LoadDeclaredVideo();
    }

    private void LoadDeclaredVideo()
    {
        if (video.IsEmpty)
        {
            return;
        }

        _lastVideoLoadAttempt = video.path;

        string full = video.Resolve(ResourceType.Video);
        if (!string.IsNullOrWhiteSpace(full))
        {
            LoadVideo(full);
        }
    }

    public override void Draw(Matrix4x4 parentMatrix)
    {
        //once per distinct resource, so a missing file is not retried every frame
        if (!video.IsEmpty && video.path != _lastVideoLoadAttempt)
        {
            LoadDeclaredVideo();
        }

        if (!isVisible) return;

        Controller.Update();

        DisplayedFrame frame = Controller.CurrentFrame;
        BaseTexture? texture = frame.Texture;

        if (!frame.IsValid || texture == null || !texture.IsValid() || texture.notFound)
        {
            return;
        }

        //a stream can change dimensions mid-playback
        size.SetContent(new Vector2(texture.Width, texture.Height));

        UpdateLocalTransformMatrix();
        UIImage.DrawFitted(texture, localTransformMatrix * parentMatrix, size,
            new RectangleF(0, 0, texture.Width, texture.Height), fit, UITint.Current * color);
    }

    public override void DrawInspector()
    {
        base.DrawInspector();

        if (ImGui.CollapsingHeader("Video"))
        {
            DTXMania.UI.Inspector.Inspector.Inspect("Fit", ref fit);

            DTXMania.UI.Inspector.ResourceEditor.Draw("File", ResourceType.Video, video, chosen =>
            {
                video = chosen;
                _lastVideoLoadAttempt = null;
                LoadDeclaredVideo();
            });

            if (ImGui.Button("Reload Video"))
            {
                _lastVideoLoadAttempt = null;
                LoadDeclaredVideo();
            }
        }

        Controller.DrawInspector(GetHashCode().ToString());
    }

    public override void Dispose()
    {
        Controller.Dispose();
        base.Dispose();
    }
}
