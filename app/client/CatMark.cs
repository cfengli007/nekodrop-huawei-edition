// SPDX-License-Identifier: GPL-2.0-only
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;

namespace NekoDrop;

/// <summary>
/// Scalable black cat mark for the manga themes, loaded directly from the
/// embedded vector asset <c>app/assets/cat-mark.svg</c> so there is a single
/// source of truth for the cat silhouette and eyes.
/// </summary>
public sealed class CatMark : FrameworkElement
{
    const string ResourceName = "NekoDrop.Assets.cat-mark.svg";

    readonly record struct Layer(Geometry Geometry, Brush Fill);
    readonly record struct SvgAsset(double ViewX, double ViewY, double ViewWidth, double ViewHeight, Layer[] Layers);

    static readonly SvgAsset Asset = LoadSvg();

    static SvgAsset LoadSvg()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Missing embedded SVG resource: {ResourceName}");
        var doc = XDocument.Load(stream);
        var root = doc.Root ?? throw new InvalidOperationException($"Empty SVG resource: {ResourceName}");

        double vx = 0, vy = 0, vw = 32, vh = 32;
        if (root.Attribute("viewBox")?.Value is { Length: > 0 } vb)
        {
            var parts = vb.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4)
            {
                vx = ParseDouble(parts[0]);
                vy = ParseDouble(parts[1]);
                vw = ParseDouble(parts[2]);
                vh = ParseDouble(parts[3]);
            }
        }

        var layers = new List<Layer>();
        foreach (var el in root.Elements())
        {
            var fillAttr = el.Attribute("fill")?.Value;
            if (string.Equals(fillAttr, "none", StringComparison.OrdinalIgnoreCase)) continue;
            var fill = FrozenBrush(string.IsNullOrWhiteSpace(fillAttr) ? "#111111" : fillAttr);

            Geometry? geo = el.Name.LocalName switch
            {
                "path" => el.Attribute("d")?.Value is { Length: > 0 } d ? Geometry.Parse(d) : null,
                "circle" => new EllipseGeometry(
                    new Point(Attr(el, "cx"), Attr(el, "cy")),
                    Attr(el, "r"), Attr(el, "r")),
                "ellipse" => new EllipseGeometry(
                    new Point(Attr(el, "cx"), Attr(el, "cy")),
                    Attr(el, "rx"), Attr(el, "ry")),
                _ => null,
            };
            if (geo is null) continue;
            if (geo.CanFreeze) geo.Freeze();
            layers.Add(new Layer(geo, fill));
        }

        if (layers.Count == 0 || vw <= 0 || vh <= 0)
            throw new InvalidOperationException($"Invalid SVG asset: {ResourceName}");
        return new SvgAsset(vx, vy, vw, vh, [.. layers]);
    }

    static double Attr(XElement el, string name) =>
        el.Attribute(name)?.Value is { Length: > 0 } v ? ParseDouble(v) : 0;

    static double ParseDouble(string s) =>
        double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    static Brush FrozenBrush(string spec)
    {
        var color = (Color)ColorConverter.ConvertFromString(spec);
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var s = Math.Min(ActualWidth / Asset.ViewWidth, ActualHeight / Asset.ViewHeight);
        if (s <= 0) return;
        var dx = (ActualWidth - Asset.ViewWidth * s) / 2.0 - Asset.ViewX * s;
        var dy = (ActualHeight - Asset.ViewHeight * s) / 2.0 - Asset.ViewY * s;

        dc.PushTransform(new TranslateTransform(dx, dy));
        dc.PushTransform(new ScaleTransform(s, s));
        foreach (var layer in Asset.Layers)
            dc.DrawGeometry(layer.Fill, null, layer.Geometry);
        dc.Pop();
        dc.Pop();
    }
}
