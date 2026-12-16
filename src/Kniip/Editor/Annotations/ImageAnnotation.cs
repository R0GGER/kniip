using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Kniip.Editor.Annotations;

/// <summary>
/// Een ingevoegde afbeelding in <see cref="RectAnnotation.Rect"/>. Hoekgrepen houden de verhouding van de afbeelding vast
/// (met Shift vrij), zijgrepen rekken uit.
/// </summary>
public sealed class ImageAnnotation : RectAnnotation
{
    private static readonly Brush ShadowFar = RenderHelpers.Freeze(new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)));
    private static readonly Brush ShadowNear = RenderHelpers.Freeze(new SolidColorBrush(Color.FromArgb(55, 0, 0, 0)));

    public ImageAnnotation(BitmapSource image)
    {
        Image = image;
    }

    /// <summary>Bevroren, zodat kopieën voor ongedaan maken en plakken dezelfde afbeelding kunnen delen.</summary>
    public BitmapSource Image { get; }

    public bool FlipX { get; set; }

    public bool FlipY { get; set; }

    public override ToolKind Kind => ToolKind.Image;

    public override bool CanRotate => true;

    public override bool CanFlip => true;

    private double Aspect => Image.PixelHeight > 0 ? Image.PixelWidth / (double)Image.PixelHeight : 1;

    public override void Render(DrawingContext dc, EditorDocument document)
    {
        Rect bounds = Rect;
        Point c = Pivot;
        bool flipped = FlipX || FlipY;
        double sx = FlipX ? -1 : 1, sy = FlipY ? -1 : 1;

        if (Style.Shadow)
        {
            double offset = Math.Max(3, Math.Min(bounds.Width, bounds.Height) / 60);
            var mask = new ImageBrush(Image);
            if (flipped)
            {
                mask.RelativeTransform = new ScaleTransform(sx, sy, 0.5, 0.5);
            }

            mask.Freeze();
            DrawShadowLayer(dc, mask, bounds, c, ShadowFar, offset * 1.6);
            DrawShadowLayer(dc, mask, bounds, c, ShadowNear, offset);
        }

        // De export tekent met NearestNeighbor; een geschaalde afbeelding moet toch vloeiend blijven.
        var group = new DrawingGroup();
        RenderOptions.SetBitmapScalingMode(group, BitmapScalingMode.HighQuality);
        using (DrawingContext gc = group.Open())
        {
            if (Angle != 0)
            {
                gc.PushTransform(new RotateTransform(Angle, c.X, c.Y));
            }

            if (flipped)
            {
                gc.PushTransform(new ScaleTransform(sx, sy, c.X, c.Y));
            }

            gc.DrawImage(Image, bounds);
        }

        dc.DrawDrawing(group);
    }

    /// <summary>De schaduw draait mee met de afbeelding, maar valt altijd rechtsonder.</summary>
    private void DrawShadowLayer(DrawingContext dc, Brush mask, Rect bounds, Point pivot, Brush brush, double offset)
    {
        dc.PushTransform(new TranslateTransform(offset, offset));
        dc.PushTransform(new RotateTransform(Angle, pivot.X, pivot.Y));
        dc.PushOpacityMask(mask);
        dc.DrawRectangle(brush, null, bounds);
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    protected override Rect CornerRect(Point anchor, Point p, bool constrain)
    {
        if (constrain)
        {
            return new Rect(anchor, p);
        }

        double width = Math.Max(Math.Abs(p.X - anchor.X), Math.Abs(p.Y - anchor.Y) * Aspect);
        double height = width / Aspect;
        return new Rect(anchor, new Point(anchor.X + (p.X >= anchor.X ? width : -width), anchor.Y + (p.Y >= anchor.Y ? height : -height)));
    }

    public override void Flip(bool horizontal)
    {
        if (horizontal)
        {
            FlipX = !FlipX;
        }
        else
        {
            FlipY = !FlipY;
        }

        Angle = NormalizeAngle(-Angle);
    }
}
