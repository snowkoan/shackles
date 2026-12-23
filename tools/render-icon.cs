#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property PublishAot=false

// Renders the Shackles app icon from vector XAML drawings.
//
//   dotnet run tools/render-icon.cs -- icon <source-dir> <output.ico> [<png-dir>]
//   dotnet run tools/render-icon.cs -- sheet <output.png> <source-dir>...
//
// A source directory holds one drawing per design grid, named <grid>.xaml (for example
// 16.xaml, 24.xaml and 48.xaml). Each output size is rendered from the drawing whose grid
// is closest in scale, so small sizes can use simplified, pixel-aligned artwork.

using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class Program
{
    // Every size Windows may request for an app icon. 16, 24, 32, 48 and 256 are the minimum.
    private static readonly int[] IconSizes = [16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256];
    private static readonly int[] PreviewSizes = [96, 64, 48, 40, 32, 24, 20, 16];
    private static readonly int[] ZoomedSizes = [16, 24, 32];
    private const int ZoomFactor = 4;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length >= 3 && args[0] == "icon")
        {
            var sources = LoadSources(args[1]);
            var images = IconSizes.Select(size => Render(SelectSource(sources, size), size)).ToArray();
            WriteIcon(args[2], images);
            if (args.Length >= 4)
            {
                Directory.CreateDirectory(args[3]);
                foreach (var image in images)
                {
                    File.WriteAllBytes(
                        Path.Combine(args[3], $"Shackles.targetsize-{image.PixelWidth}.png"),
                        EncodePng(image));
                }
            }

            Console.WriteLine($"Wrote {args[2]} ({string.Join(", ", IconSizes)} px).");
            return 0;
        }

        if (args.Length >= 3 && args[0] == "sheet")
        {
            var sheet = RenderSheet(args[2..]);
            File.WriteAllBytes(args[1], EncodePng(sheet));
            Console.WriteLine($"Wrote {args[1]} ({sheet.PixelWidth}x{sheet.PixelHeight}).");
            return 0;
        }

        Console.Error.WriteLine("Usage: icon <source-dir> <output.ico> [<png-dir>] | sheet <output.png> <source-dir>...");
        return 2;
    }

    private static SortedDictionary<int, string> LoadSources(string directory)
    {
        var sources = new SortedDictionary<int, string>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.xaml"))
        {
            if (int.TryParse(
                    Path.GetFileNameWithoutExtension(path),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var grid))
            {
                sources[grid] = path;
            }
        }

        return sources.Count == 0
            ? throw new InvalidOperationException($"'{directory}' has no <grid>.xaml drawings.")
            : sources;
    }

    private static string SelectSource(SortedDictionary<int, string> sources, int size) =>
        sources.MinBy(source => (Math.Abs(Math.Log((double)size / source.Key)), -source.Key)).Value;

    private static RenderTargetBitmap Render(string xamlPath, int size)
    {
        var drawing = (UIElement)XamlReader.Parse(File.ReadAllText(xamlPath));
        var host = new Viewbox { Width = size, Height = size, Stretch = Stretch.Uniform, Child = drawing };
        host.Measure(new Size(size, size));
        host.Arrange(new Rect(0, 0, size, size));
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(host);
        bitmap.Freeze();
        return bitmap;
    }

    private static RenderTargetBitmap RenderSheet(IReadOnlyList<string> sourceDirectories)
    {
        var rows = new StackPanel { Background = Brushes.White };
        foreach (var directory in sourceDirectories)
        {
            var sources = LoadSources(directory);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16) };
            row.Children.Add(new TextBlock
            {
                Text = Path.GetFileName(Path.TrimEndingDirectorySeparator(directory)),
                Width = 120,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(Panel(Color.FromRgb(0xF3, 0xF3, 0xF3), sources, includeLarge: true));
            row.Children.Add(Panel(Color.FromRgb(0x20, 0x20, 0x20), sources, includeLarge: true));
            var zoomed = new StackPanel { Orientation = Orientation.Horizontal, Background = new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3)) };
            foreach (var size in ZoomedSizes)
            {
                var image = Image(Render(SelectSource(sources, size), size), ZoomFactor);
                image.Margin = new Thickness(8);
                image.VerticalAlignment = VerticalAlignment.Center;
                zoomed.Children.Add(image);
            }

            row.Children.Add(zoomed);
            rows.Children.Add(row);
        }

        var root = new Border { Child = rows, UseLayoutRounding = true, SnapsToDevicePixels = true };
        root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        root.Arrange(new Rect(root.DesiredSize));
        var width = (int)Math.Ceiling(root.DesiredSize.Width);
        var height = (int)Math.Ceiling(root.DesiredSize.Height);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        bitmap.Freeze();
        return bitmap;
    }

    private static StackPanel Panel(Color background, SortedDictionary<int, string> sources, bool includeLarge)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Background = new SolidColorBrush(background),
            Margin = new Thickness(0, 0, 16, 0)
        };
        var sizes = includeLarge ? PreviewSizes.Prepend(256) : PreviewSizes;
        foreach (var size in sizes)
        {
            var image = Image(Render(SelectSource(sources, size), size), 1);
            image.Margin = new Thickness(8);
            image.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(image);
        }

        return panel;
    }

    private static Image Image(BitmapSource source, int scale)
    {
        var image = new Image
        {
            Source = source,
            Width = source.PixelWidth * scale,
            Height = source.PixelHeight * scale,
            Stretch = Stretch.Fill
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        return image;
    }

    private static byte[] EncodePng(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static void WriteIcon(string path, RenderTargetBitmap[] images)
    {
        var payloads = images.Select(EncodeIconImage).ToArray();
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)images.Length);
        var offset = 6 + (16 * images.Length);
        for (var index = 0; index < images.Length; index++)
        {
            var size = images[index].PixelWidth;
            writer.Write((byte)(size >= 256 ? 0 : size));
            writer.Write((byte)(size >= 256 ? 0 : size));
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(payloads[index].Length);
            writer.Write(offset);
            offset += payloads[index].Length;
        }

        foreach (var payload in payloads)
        {
            writer.Write(payload);
        }
    }

    // Sizes below 256 px are stored as 32-bit DIBs for the widest compatibility; 256 px is PNG.
    private static byte[] EncodeIconImage(BitmapSource image)
    {
        var size = image.PixelWidth;
        if (size >= 256)
        {
            return EncodePng(image);
        }

        var straightAlpha = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var stride = size * 4;
        var pixels = new byte[stride * size];
        straightAlpha.CopyPixels(pixels, stride, 0);
        var maskStride = (size + 31) / 32 * 4;
        var mask = new byte[maskStride * size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (pixels[(y * stride) + (x * 4) + 3] == 0)
                {
                    mask[((size - 1 - y) * maskStride) + (x / 8)] |= (byte)(0x80 >> (x % 8));
                }
            }
        }

        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(40);
        writer.Write(size);
        writer.Write(size * 2);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(0);
        writer.Write(pixels.Length + mask.Length);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        for (var row = size - 1; row >= 0; row--)
        {
            writer.Write(pixels, row * stride, stride);
        }

        writer.Write(mask);
        return stream.ToArray();
    }
}
