using System;
using System.Collections.Generic;
using System.Linq;

namespace RevoBIM.Arcade.Games.Snake
{
    /// <summary>
    /// The rules of Snake, no drawing and no timing, so they can be checked without a window. The outer
    /// ring of cells is a wall, except a gap of <see cref="GapWidth"/> cells in the middle of each side:
    /// the snake goes out through a gap and comes back in through the gap on the opposite side.
    /// </summary>
    public sealed class SnakeModel
    {
        public const int Cols = 19, Rows = 21, GapWidth = 3;

        /// <summary>True for a wall cell: the outer ring, less the middle gap on each side.</summary>
        public static bool IsWall(int x, int y)
        {
            bool edgeX = x == 0 || x == Cols - 1, edgeY = y == 0 || y == Rows - 1;
            if (!edgeX && !edgeY) return false;
            if (edgeX && edgeY) return true;                                   // corners are always wall
            if (edgeY) return Math.Abs(x - Cols / 2) > GapWidth / 2;           // top and bottom: gap round the middle column
            return Math.Abs(y - Rows / 2) > GapWidth / 2;                      // left and right: gap round the middle row
        }

        public static readonly (int X, int Y) Up = (0, -1), Down = (0, 1), Left = (-1, 0), Right = (1, 0);

        readonly Random _random;

        /// <summary>Head first.</summary>
        public List<(int X, int Y)> Body { get; private set; }
        /// <summary>Where each segment was before the last step, for smooth drawing.</summary>
        public List<(int X, int Y)> Previous { get; private set; }
        public (int X, int Y) Direction { get; private set; } = Right;
        public (int X, int Y) Wanted { get; private set; } = Right;
        public (int X, int Y) Food { get; internal set; }
        public int Score { get; private set; }
        public bool Over { get; private set; }

        public SnakeModel(int? seed = null)
        {
            _random = seed.HasValue ? new Random(seed.Value) : new Random();
            int middle = Rows / 2;
            Body = new List<(int, int)> { (6, middle), (5, middle), (4, middle) };
            Previous = new List<(int, int)>(Body);
            PlaceFood();
        }

        /// <summary>Asks for a turn. A snake cannot double back on itself.</summary>
        public void Turn((int X, int Y) wanted)
        {
            if (Over) return;
            if (wanted.X + Direction.X == 0 && wanted.Y + Direction.Y == 0) return;
            Wanted = wanted;
        }

        /// <summary>One move. Returns true if the snake ate.</summary>
        public bool Step()
        {
            if (Over) return false;
            Direction = Wanted;
            var head = Body[0];
            // Off the board is only reachable through a gap; it comes back in on the opposite side.
            var next = (X: (head.X + Direction.X + Cols) % Cols, Y: (head.Y + Direction.Y + Rows) % Rows);

            // The tail is about to move out of the way, so it is not an obstacle.
            if (IsWall(next.X, next.Y) || Body.Take(Body.Count - 1).Contains(next))
            {
                Over = true;
                return false;
            }

            Previous = new List<(int, int)>(Body);
            Body.Insert(0, next);
            if (next == Food)
            {
                Score += 10;
                PlaceFood();
                return true;
            }
            Body.RemoveAt(Body.Count - 1);
            return false;
        }

        void PlaceFood()
        {
            var free = new List<(int X, int Y)>();
            for (int c = 0; c < Cols; c++)
                for (int r = 0; r < Rows; r++)
                    if (!IsWall(c, r) && !Body.Contains((c, r))) free.Add((c, r));
            if (free.Count == 0) { Over = true; return; }
            Food = free[_random.Next(free.Count)];
        }
    }
}
