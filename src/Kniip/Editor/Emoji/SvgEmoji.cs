using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;

namespace Kniip.Editor.Emoji;

/// <summary>
/// Leest een Twemoji-SVG uit twemoji-svg.zip (zie tools/fetch-emoji-svg.ps1) als vectortekening.
/// Alleen wat Twemoji gebruikt: path, circle, ellipse, rect, g, clipPath, fill, stroke, opacity en transform.
/// </summary>
internal static class SvgEmoji
{
    private const string ZipUri = "pack://application:,,,/Assets/Emoji/twemoji-svg.zip";

    private sealed record Paint(Brush? Fill, FillRule FillRule, Brush? Stroke, double StrokeWidth, PenLineCap LineCap);

    /// <summary>Null als de emoji geen SVG heeft of die niet te lezen is.</summary>
    public static ImageSource? Load(string unified)
    {
        try
        {
            XDocument? doc = ReadEntry(unified + ".svg");
            return doc?.Root == null ? null : Build(doc.Root);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Xml.XmlException or FormatException
                                       or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    private static XDocument? ReadEntry(string name)
    {
        System.Windows.Resources.StreamResourceInfo? info = Application.GetResourceStream(new Uri(ZipUri));
        if (info == null)
        {
            return null;
        }

        using Stream stream = info.Stream;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        ZipArchiveEntry? entry = zip.GetEntry(name);
        if (entry == null)
        {
            return null;
        }

        using Stream entryStream = entry.Open();
        return XDocument.Load(entryStream);
    }

    private static ImageSource Build(XElement svg)
    {
        Rect viewBox = ParseViewBox(svg.Attribute("viewBox")?.Value) ?? new Rect(0, 0, 36, 36);
        var clips = new Dictionary<string, Geometry>();
        foreach (XElement clip in svg.Descendants().Where(e => e.Name.LocalName == "clipPath"))
        {
            if (clip.Attribute("id")?.Value is string id)
            {
                var group = new GeometryGroup { FillRule = FillRule.Nonzero };
                foreach (XElement child in clip.Elements())
                {
                    if (ShapeGeometry(child) is Geometry g)
                    {
                        group.Children.Add(g);
                    }
                }

                clips[id] = group;
            }
        }

        var root = new DrawingGroup { ClipGeometry = new RectangleGeometry(viewBox) };
        // Een onzichtbaar vlak ter grootte van de viewBox, zodat DrawImage de hele viewBox schaalt en niet alleen de inhoud.
        root.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(viewBox)));
        var paint = new Paint(Brushes.Black, FillRule.Nonzero, null, 1, PenLineCap.Flat);
        AddChildren(root, svg, paint, clips);

        var image = new DrawingImage(root);
        image.Freeze();
        return image;
    }

    private static void AddChildren(DrawingGroup target, XElement parent, Paint inherited, Dictionary<string, Geometry> clips)
    {
        foreach (XElement e in parent.Elements())
        {
            string name = e.Name.LocalName;
            if (name is "defs" or "clipPath")
            {
                continue;
            }

            Paint paint = ReadPaint(e, inherited);
            double opacity = Number(e.Attribute("opacity")?.Value, 1);
            Geometry? clip = ClipFor(e, clips);

            if (name == "g")
            {
                var group = new DrawingGroup { Opacity = opacity, ClipGeometry = clip };
                if (ParseTransform(e.Attribute("transform")?.Value) is Transform t)
                {
                    group.Transform = t;
                }

                AddChildren(group, e, paint, clips);
                target.Children.Add(group);
                continue;
            }

            if (ShapeGeometry(e, paint.FillRule) is not Geometry geometry)
            {
                continue;
            }

            Pen? pen = paint.Stroke == null ? null : new Pen(paint.Stroke, paint.StrokeWidth)
            {
                StartLineCap = paint.LineCap,
                EndLineCap = paint.LineCap
            };
            Drawing drawing = new GeometryDrawing(paint.Fill, pen, geometry);
            if (opacity < 1 || clip != null)
            {
                var wrapper = new DrawingGroup { Opacity = opacity, ClipGeometry = clip };
                wrapper.Children.Add(drawing);
                drawing = wrapper;
            }

            target.Children.Add(drawing);
        }
    }

    private static Geometry? ClipFor(XElement e, Dictionary<string, Geometry> clips)
    {
        string? value = e.Attribute("clip-path")?.Value;
        if (value == null || !value.StartsWith("url(#", StringComparison.Ordinal))
        {
            return null;
        }

        return clips.TryGetValue(value[5..].TrimEnd(')'), out Geometry? clip) ? clip : null;
    }

    private static Paint ReadPaint(XElement e, Paint inherited)
    {
        Paint paint = inherited;
        FillRule rule = e.Attribute("fill-rule")?.Value switch
        {
            "evenodd" => FillRule.EvenOdd,
            "nonzero" => FillRule.Nonzero,
            _ => inherited.FillRule
        };
        paint = paint with { FillRule = rule };

        double fillOpacity = Number(e.Attribute("fill-opacity")?.Value, 1);
        if (e.Attribute("fill")?.Value is string fill)
        {
            paint = paint with { Fill = ParseBrush(fill, fillOpacity) };
        }
        else if (fillOpacity < 1 && paint.Fill != null)
        {
            Brush faded = paint.Fill.Clone();
            faded.Opacity *= fillOpacity;
            faded.Freeze();
            paint = paint with { Fill = faded };
        }

        if (e.Attribute("stroke")?.Value is string stroke)
        {
            paint = paint with { Stroke = ParseBrush(stroke, Number(e.Attribute("stroke-opacity")?.Value, 1)) };
        }

        if (e.Attribute("stroke-width")?.Value is string width)
        {
            paint = paint with { StrokeWidth = Number(width, 1) };
        }

        if (e.Attribute("stroke-linecap")?.Value is string cap)
        {
            paint = paint with
            {
                LineCap = cap switch { "round" => PenLineCap.Round, "square" => PenLineCap.Square, _ => PenLineCap.Flat }
            };
        }

        return paint;
    }

    private static Brush? ParseBrush(string value, double opacity)
    {
        if (value == "none")
        {
            return null;
        }

        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value)) { Opacity = opacity };
        brush.Freeze();
        return brush;
    }

    private static Geometry? ShapeGeometry(XElement e, FillRule rule = FillRule.Nonzero)
    {
        Geometry? geometry = e.Name.LocalName switch
        {
            "path" when e.Attribute("d")?.Value is string d => SvgPathParser.Parse(d, rule),
            "circle" => new EllipseGeometry(new Point(Number(e, "cx"), Number(e, "cy")), Number(e, "r"), Number(e, "r")),
            "ellipse" => new EllipseGeometry(new Point(Number(e, "cx"), Number(e, "cy")), Number(e, "rx"), Number(e, "ry")),
            "rect" => new RectangleGeometry(new Rect(Number(e, "x"), Number(e, "y"), Number(e, "width"), Number(e, "height")),
                Number(e, "rx"), Number(e.Attribute("ry")?.Value, Number(e, "rx"))),
            _ => null
        };
        if (geometry != null && ParseTransform(e.Attribute("transform")?.Value) is Transform t)
        {
            geometry.Transform = t;
        }

        return geometry;
    }

    private static Transform? ParseTransform(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        Matrix result = Matrix.Identity;
        foreach (string part in value.Split(')', StringSplitOptions.RemoveEmptyEntries))
        {
            int open = part.IndexOf('(');
            if (open < 0)
            {
                continue;
            }

            string kind = part[..open].Trim().TrimStart(',').Trim();
            double[] a = Numbers(part[(open + 1)..]);
            var m = Matrix.Identity;
            switch (kind)
            {
                case "matrix" when a.Length == 6:
                    m = new Matrix(a[0], a[1], a[2], a[3], a[4], a[5]);
                    break;
                case "translate" when a.Length >= 1:
                    m.Translate(a[0], a.Length > 1 ? a[1] : 0);
                    break;
                case "scale" when a.Length >= 1:
                    m.Scale(a[0], a.Length > 1 ? a[1] : a[0]);
                    break;
                case "rotate" when a.Length >= 3:
                    m.RotateAt(a[0], a[1], a[2]);
                    break;
                case "rotate" when a.Length >= 1:
                    m.Rotate(a[0]);
                    break;
                default:
                    continue;
            }

            // SVG past de laatst genoemde transformatie als eerste toe.
            result = m * result;
        }

        return new MatrixTransform(result);
    }

    private static Rect? ParseViewBox(string? value)
    {
        double[] v = value == null ? Array.Empty<double>() : Numbers(value);
        return v.Length == 4 && v[2] > 0 && v[3] > 0 ? new Rect(v[0], v[1], v[2], v[3]) : null;
    }

    private static double[] Numbers(string text) =>
        text.Split(new[] { ' ', ',', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => double.Parse(s, CultureInfo.InvariantCulture))
            .ToArray();

    private static double Number(XElement e, string attribute) => Number(e.Attribute(attribute)?.Value, 0);

    private static double Number(string? value, double fallback) =>
        value != null && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;
}

/// <summary>SVG-padgegevens, ook in de compacte vorm van svgo (".5.5", "-1-2", boogvlaggen zonder spaties).</summary>
internal sealed class SvgPathParser
{
    private readonly string _d;
    private int _pos;

    private SvgPathParser(string d) => _d = d;

    public static Geometry Parse(string d, FillRule rule)
    {
        var geometry = new PathGeometry { FillRule = rule };
        new SvgPathParser(d).Build(geometry);
        return geometry;
    }

    private void Build(PathGeometry geometry)
    {
        PathFigure? figure = null;
        Point current = default, start = default, lastControl = default;
        char command = ' ', previous = ' ';

        void LineTo(Point p)
        {
            Figure().Segments.Add(new LineSegment(p, true));
            current = p;
        }

        PathFigure Figure()
        {
            if (figure == null)
            {
                figure = new PathFigure { StartPoint = current, IsFilled = true };
                geometry.Figures.Add(figure);
                start = current;
            }

            return figure;
        }

        while (true)
        {
            SkipSeparators();
            if (_pos >= _d.Length)
            {
                break;
            }

            char c = _d[_pos];
            if (char.IsLetter(c))
            {
                command = c;
                _pos++;
            }
            else if (command == ' ')
            {
                throw new FormatException("Padgegevens beginnen niet met een opdracht.");
            }

            bool relative = char.IsLower(command);
            Vector offset = relative ? (Vector)current : default;
            switch (char.ToUpperInvariant(command))
            {
                case 'M':
                    current = ReadPoint() + offset;
                    figure = new PathFigure { StartPoint = current, IsFilled = true };
                    geometry.Figures.Add(figure);
                    start = current;
                    // Volgende coördinaatparen zonder opdracht zijn lijnen.
                    command = relative ? 'l' : 'L';
                    break;
                case 'L':
                    LineTo(ReadPoint() + offset);
                    break;
                case 'H':
                    LineTo(new Point(ReadNumber() + (relative ? current.X : 0), current.Y));
                    break;
                case 'V':
                    LineTo(new Point(current.X, ReadNumber() + (relative ? current.Y : 0)));
                    break;
                case 'C':
                {
                    Point c1 = ReadPoint() + offset, c2 = ReadPoint() + offset, end = ReadPoint() + offset;
                    Figure().Segments.Add(new BezierSegment(c1, c2, end, true));
                    lastControl = c2;
                    current = end;
                    break;
                }
                case 'S':
                {
                    Point c1 = previous is 'C' or 'S' ? current + (current - lastControl) : current;
                    Point c2 = ReadPoint() + offset, end = ReadPoint() + offset;
                    Figure().Segments.Add(new BezierSegment(c1, c2, end, true));
                    lastControl = c2;
                    current = end;
                    break;
                }
                case 'Q':
                {
                    Point c1 = ReadPoint() + offset, end = ReadPoint() + offset;
                    Figure().Segments.Add(new QuadraticBezierSegment(c1, end, true));
                    lastControl = c1;
                    current = end;
                    break;
                }
                case 'T':
                {
                    Point c1 = previous is 'Q' or 'T' ? current + (current - lastControl) : current;
                    Point end = ReadPoint() + offset;
                    Figure().Segments.Add(new QuadraticBezierSegment(c1, end, true));
                    lastControl = c1;
                    current = end;
                    break;
                }
                case 'A':
                {
                    double rx = Math.Abs(ReadNumber()), ry = Math.Abs(ReadNumber()), angle = ReadNumber();
                    bool large = ReadFlag(), sweep = ReadFlag();
                    Point end = ReadPoint() + offset;
                    Figure().Segments.Add(new ArcSegment(end, new Size(rx, ry), angle, large,
                        sweep ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true));
                    current = end;
                    break;
                }
                case 'Z':
                    if (figure != null)
                    {
                        figure.IsClosed = true;
                    }

                    current = start;
                    figure = null;
                    break;
                default:
                    throw new FormatException($"Onbekende padopdracht '{command}'.");
            }

            previous = char.ToUpperInvariant(command);
        }
    }

    private void SkipSeparators()
    {
        while (_pos < _d.Length && (char.IsWhiteSpace(_d[_pos]) || _d[_pos] == ','))
        {
            _pos++;
        }
    }

    private Point ReadPoint()
    {
        double x = ReadNumber();
        return new Point(x, ReadNumber());
    }

    private bool ReadFlag()
    {
        SkipSeparators();
        if (_pos >= _d.Length || (_d[_pos] != '0' && _d[_pos] != '1'))
        {
            throw new FormatException("Boogvlag verwacht.");
        }

        return _d[_pos++] == '1';
    }

    private double ReadNumber()
    {
        SkipSeparators();
        int begin = _pos;
        if (_pos < _d.Length && _d[_pos] is '+' or '-')
        {
            _pos++;
        }

        bool dot = false;
        while (_pos < _d.Length && (char.IsDigit(_d[_pos]) || (_d[_pos] == '.' && !dot)))
        {
            dot |= _d[_pos] == '.';
            _pos++;
        }

        if (_pos < _d.Length && _d[_pos] is 'e' or 'E' && _pos + 1 < _d.Length && (char.IsDigit(_d[_pos + 1]) || _d[_pos + 1] is '+' or '-'))
        {
            _pos += 2;
            while (_pos < _d.Length && char.IsDigit(_d[_pos]))
            {
                _pos++;
            }
        }

        if (_pos == begin)
        {
            throw new FormatException("Getal verwacht.");
        }

        return double.Parse(_d.AsSpan(begin, _pos - begin), NumberStyles.Float, CultureInfo.InvariantCulture);
    }
}
