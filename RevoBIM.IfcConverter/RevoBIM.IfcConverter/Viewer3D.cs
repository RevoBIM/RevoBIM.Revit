using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RevoBIM.IfcConverter
{
    /// <summary>The model of the Inspect and match window in 3D. The groups and categories stay that window's: this passes them to the page, and the page's choices back.</summary>
    internal sealed class Viewer3D : ViewerWindow
    {
        private readonly InspectWindow inspect;
        private string shown = "";

        internal Viewer3D(InspectWindow inspect) : base("RevoBIM IFC Converter - 3D viewer", "3D viewer")
        {
            this.inspect = inspect;
            shown = inspect.ShownFile;
        }

        protected override string Source { get { return shown; } }
        protected override string Caption { get { return Path.GetFileName(shown); } }
        protected override void Begun() { Groups(); }

        /// <summary>The groups as the window lists them now, with the model first when it is another one.</summary>
        internal void Groups()
        {
            string file = inspect.ShownFile;
            if (file.Length == 0) return;
            if (file != shown)
            {
                shown = file;
                Restart();
                return;
            }
            Send(new
            {
                type = "groups", file, ways = inspect.WayTitles, way = inspect.WayIndex, picks = inspect.Choices.Select(pick => new[] { pick.Name, pick.Value }),
                rows = inspect.Shown.Select(row => Row(row, inspect.Numbers(row).ToArray())),
            });
        }

        /// <summary>The same groups, after a category was chosen here or in the window.</summary>
        internal void Update() { Send(new { type = "update", rows = inspect.Shown.Select(row => Row(row, null)) }); }

        private Dictionary<string, object> Row(InspectWindow.GroupRow row, int[] ids)
        {
            var one = new Dictionary<string, object>
            {
                ["key"] = row.Value, ["title"] = row.Title, ["count"] = row.Members.Count, ["now"] = row.Now, ["choice"] = row.Choice.Value, ["choiceName"] = row.Choice.Name,
                ["lost"] = row.LostCount, ["number"] = row.Order, ["lostIds"] = inspect.LostNumbers(row).ToArray(), ["hint"] = row.Open ? row.Hint : "", ["hintValue"] = row.Suggestion,
            };
            if (ids != null) one["ids"] = ids;
            return one;
        }

        protected override void Hear(string type, Dictionary<string, object> message)
        {
            switch (type)
            {
                case "way":
                    inspect.WayIndex = (int)message["index"];
                    break;
                case "choose":
                    inspect.Choose(((System.Collections.ArrayList)message["keys"]).Cast<string>().ToList(), (string)message["value"], (bool)message["rest"]);
                    break;
                case "facts":
                    int id = Convert.ToInt32(message["id"]);
                    List<string[]> facts = inspect.FactsOf(id, out string name);
                    Send(new { type = "facts", id, name, facts });
                    inspect.Point(id);
                    break;
            }
        }
    }
}
