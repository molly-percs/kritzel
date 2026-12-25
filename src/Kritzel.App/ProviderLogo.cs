using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Kritzel.Core.Processing;
using Path = System.Windows.Shapes.Path;

namespace Kritzel.App;

/// <summary>
/// The logo of a provider, drawn from the file the provider publishes and
/// changed in nothing but its size. It only says whose models are meant. A
/// server of somebody's own has none and gets a plain symbol.
/// </summary>
/// <remarks>Where the files come from and on what terms is in THIRD-PARTY-NOTICES.md.</remarks>
internal sealed class ProviderLogo : FrameworkElement
{
    private static readonly DependencyProperty InkProperty = DependencyProperty.Register(
        "Ink", typeof(Brush), typeof(ProviderLogo), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly ModelProvider provider;

    private ProviderLogo(ModelProvider provider, double size)
    {
        this.provider = provider;
        Width = Height = size;
        IsHitTestVisible = false;
        // OpenAI publishes a black and a white one, and this tells which can be seen here.
        SetResourceReference(InkProperty, Brand.Text);
    }

    public static FrameworkElement For(ModelProvider provider, double size)
    {
        if (provider != ModelProvider.OwnServer) return new ProviderLogo(provider, size) { VerticalAlignment = VerticalAlignment.Center };
        var symbol = Ui.Symbol("\uE968");
        (symbol.FontSize, symbol.Width, symbol.VerticalAlignment) = (size, size, VerticalAlignment.Center);
        return symbol;
    }

    public static new string Name(ModelProvider provider) => provider switch
    {
        ModelProvider.ChatGpt => "ChatGPT",
        ModelProvider.Claude => "Claude",
        ModelProvider.Gemini => "Gemini",
        _ => Core.Localization.Localized.T("Custom server", "Eigener Server"),
    };

    protected override void OnRender(DrawingContext context)
    {
        var light = GetValue(InkProperty) is SolidColorBrush ink && Brand.Luminance(ink.Color) > 0.4;
        var logo = Logo.Of(provider switch
        {
            ModelProvider.ChatGpt => light ? "OAI_OpenAI-Blossom_White" : "OAI_OpenAI-Blossom_Black",
            ModelProvider.Claude => "Claude-Spark-Clay",
            _ => "antigravity-symbol-full-color",
        });
        // The files leave different room around the sign: measured by the sign
        // they are one size, and the room lies over what is empty here anyway.
        var sign = logo.Sign;
        var scale = Math.Min(RenderSize.Width / sign.Width, RenderSize.Height / sign.Height);
        context.PushTransform(new MatrixTransform(scale, 0, 0, scale,
            RenderSize.Width / 2 - scale * (sign.X + sign.Width / 2), RenderSize.Height / 2 - scale * (sign.Y + sign.Height / 2)));
        context.DrawDrawing(logo.Drawing);
        context.Pop();
    }

    /// <summary>One logo file as WPF draws it, and where in it the sign is.</summary>
    internal sealed record Logo(Drawing Drawing, Rect Sign)
    {
        private static readonly Dictionary<string, Logo> Known = [];

        public static Logo Of(string file)
        {
            lock (Known) return Known.TryGetValue(file, out var logo) ? logo : Known[file] = Read(file);
        }

        private static Logo Read(string file)
        {
            using var stream = Application.GetResourceStream(new Uri($"/kritzel;component/Assets/logos/{file}.svg", UriKind.Relative))!.Stream;
            var svg = XDocument.Load(stream).Root!;
            XNamespace ns = "http://www.w3.org/2000/svg";
            var drawing = new DrawingGroup();
            foreach (var path in svg.Elements(ns + "path")) drawing.Children.Add(new GeometryDrawing(Fill(path), null, Shape(path)));
            var sign = drawing.Bounds;
            // Google's sign is an outline over blurred spots of colour. The
            // outline stays a shape; the spots have no edges, so they are
            // blurred once and kept as a picture.
            if (svg.Elements(ns + "g").FirstOrDefault(group => group.Attribute("mask") is not null) is { } masked)
            {
                var outline = Shape(svg.Descendants(ns + "mask").Single().Element(ns + "path")!);
                var whole = new Rect(0, 0, Number(svg, "width"), Number(svg, "height"));
                var spots = new DrawingGroup { ClipGeometry = outline };
                spots.Children.Add(new ImageDrawing(Spots(svg, ns, masked, whole), whole));
                drawing.Children.Add(spots);
            }
            drawing.Freeze();
            return new Logo(drawing, sign);
        }

        private static RenderTargetBitmap Spots(XElement svg, XNamespace ns, XElement masked, Rect whole)
        {
            // At half size, because WPF blurs by no more than 100 pixels.
            const double scale = 0.5;
            var blurs = svg.Descendants(ns + "filter").ToDictionary(filter => (string)filter.Attribute("id")!, filter => Number(filter.Element(ns + "feGaussianBlur")!, "stdDeviation"));
            var canvas = new System.Windows.Controls.Canvas { Width = whole.Width * scale, Height = whole.Height * scale };
            foreach (var group in masked.Elements(ns + "g"))
            {
                var element = group.Elements().Single();
                var shape = element.Name == ns + "path" ? Shape(element)
                    : new EllipseGeometry(new Point(Number(element, "cx"), Number(element, "cy")), Number(element, "rx"), Number(element, "ry"));
                shape = shape.Clone();
                shape.Transform = new MatrixTransform(Placed((string?)element.Attribute("transform")) * new Matrix(scale, 0, 0, scale, 0, 0));
                var blur = blurs[((string)group.Attribute("filter")!)[5..^1]];
                // WPF's radius is three standard deviations.
                canvas.Children.Add(new Path { Data = shape, Fill = Fill(element), Effect = new BlurEffect { Radius = 3 * blur * scale, RenderingBias = RenderingBias.Quality } });
            }
            canvas.Measure(new Size(canvas.Width, canvas.Height));
            canvas.Arrange(new Rect(0, 0, canvas.Width, canvas.Height));
            var picture = new RenderTargetBitmap((int)Math.Ceiling(canvas.Width), (int)Math.Ceiling(canvas.Height), 96, 96, PixelFormats.Pbgra32);
            picture.Render(canvas);
            picture.Freeze();
            return picture;
        }

        private static Matrix Placed(string? transform)
        {
            if (transform is null) return Matrix.Identity;
            var values = transform[(transform.IndexOf('(') + 1)..^1].Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray();
            if (transform.StartsWith("matrix", StringComparison.Ordinal)) return new Matrix(values[0], values[1], values[2], values[3], values[4], values[5]);
            var turned = Matrix.Identity;
            turned.RotateAt(values[0], values[1], values[2]);
            return turned;
        }

        /// <summary>F1 is the fill rule SVG has unless told otherwise.</summary>
        private static Geometry Shape(XElement path) => Geometry.Parse("F1 " + (string)path.Attribute("d")!);

        private static SolidColorBrush Fill(XElement element) => new((Color)ColorConverter.ConvertFromString((string)element.Attribute("fill")!));

        private static double Number(XElement element, string name) => double.Parse((string)element.Attribute(name)!, CultureInfo.InvariantCulture);
    }
}
