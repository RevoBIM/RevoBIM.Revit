using System;
using System.Collections.Generic;
using System.Windows;

namespace RevoBIM.Redline.Core
{
    /// <summary>Pixels as BGRx, top row first.</summary>
    public sealed record Raster(int Width, int Height, byte[] Pixels);

    /// <summary>An open drawing. The canvas and tools know only this, never the kind of file. Calls may block: never make them on the UI thread, except the sizes, which are read on opening.</summary>
    public interface IReviewDocument : IDisposable
    {
        string Path { get; }
        int PageCount { get; }
        /// <summary>Goes up each time the same page would be drawn differently, as when a layer is switched off. Finished tiles are kept by it.</summary>
        int Look { get; }
        /// <summary>Points, as seen before the view is turned.</summary>
        Size PageSize(int page);
        /// <param name="turn">Quarter turns of the view, clockwise, on top of the page's own.</param>
        /// <param name="scale">Pixels for each point. x and y are the tile's top left in the whole page's pixels.</param>
        Raster Draw(int page, int turn, double scale, int x, int y, int width, int height);
        PageTransform Transform(int page, int turn);
    }

    /// <summary>Boxes are in page coordinates. One hit can have several, when it runs over a line.</summary>
    public sealed record TextHit(int Page, List<Rect> Boxes);

    public interface ITextSource
    {
        List<TextHit> Find(int page, string words);
    }

    /// <summary>Page is -1 when it leads nowhere in this drawing.</summary>
    public sealed record Bookmark(string Title, int Page, List<Bookmark> Children);

    /// <summary>Locked: the file asks for it not to be switched.</summary>
    public sealed record Layer(int Index, string Name, bool Shown, bool Locked);

    public sealed record Details(List<(string Name, string Value)> Facts, List<Bookmark> Bookmarks, List<Layer> Layers, List<string> Warnings);

    public interface IDetails
    {
        /// <summary>Reads through the whole file, so it can take a while on a big one.</summary>
        Details Read();
    }

    public interface ILayers
    {
        /// <summary>Changes what is drawn. The file is not changed.</summary>
        void ShowLayers(IReadOnlyCollection<int> shown);
    }
}
