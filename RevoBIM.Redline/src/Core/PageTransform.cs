namespace RevoBIM.Redline.Core
{
    /// <summary>
    /// Between a page's own coordinates (points, y up, before rotation) and the page as it is seen (points from its top left, y down).
    /// The only place that knows about rotation, the crop box and which way is up. Markups are always kept in page coordinates.
    /// </summary>
    public sealed class PageTransform(double left, double bottom, double right, double top, int rotate)
    {
        public int Rotate { get; } = ((rotate % 360) + 360) % 360;
        bool Turned => Rotate is 90 or 270;
        public double Width => Turned ? top - bottom : right - left;
        public double Height => Turned ? right - left : top - bottom;

        public (double X, double Y) ToView(double x, double y) => Rotate switch
        {
            90 => (y - bottom, x - left),
            180 => (right - x, y - bottom),
            270 => (top - y, right - x),
            _ => (x - left, top - y),
        };

        public (double X, double Y) ToPage(double x, double y) => Rotate switch
        {
            90 => (y + left, x + bottom),
            180 => (right - x, y + bottom),
            270 => (right - y, top - x),
            _ => (x + left, top - y),
        };
    }
}
