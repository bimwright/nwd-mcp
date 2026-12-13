#nullable disable
using System.Windows;
using System.Windows.Media;

namespace Bimwright.Nwd.Shared.Views
{
    /// <summary>Original BIMwright vector artwork of the Reports window chrome.</summary>
    internal static class ReportAssets
    {
        public static readonly SolidColorBrush Navy = Brush("#0C3F76");
        public static readonly SolidColorBrush Green = Brush("#589039");
        public static readonly DrawingImage Report = CreateReport();

        private static DrawingImage CreateReport()
        {
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open())
            {
                dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 32, 32));
                dc.DrawGeometry(Brushes.White, Pen(Navy), Geometry.Parse("M7,3 L20,3 L26,9 L26,28 Q26,29 25,29 L7,29 Q6,29 6,28 L6,4 Q6,3 7,3 Z"));
                dc.DrawGeometry(null, Pen(Green), Geometry.Parse("M20,3 V9 H26 M11,14 H21 M11,19 H21 M11,24 H18"));
            }
            return Freeze(drawing);
        }

        private static DrawingImage Freeze(DrawingGroup drawing)
        {
            drawing.Freeze();
            var image = new DrawingImage(drawing);
            image.Freeze();
            return image;
        }
        private static Pen Pen(Brush brush) => new Pen(brush, 1.8) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        private static SolidColorBrush Brush(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }
    }
}
