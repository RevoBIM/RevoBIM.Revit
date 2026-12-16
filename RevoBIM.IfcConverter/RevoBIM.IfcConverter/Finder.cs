using System;
using System.Collections.Generic;
using System.Linq;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.IfcConverter
{
    /// <summary>
    /// The keyword search over everything an IFC says about an element: its names, class, tree and the values of its properties.
    /// Every word has to be somewhere; words in double quotes go together. Property sets and headings are shared by many elements, so each is only looked at once.
    /// </summary>
    internal sealed class Finder
    {
        private sealed class Word
        {
            internal string Text;
            internal readonly Dictionary<Dictionary<string, string>, bool> Sets = new Dictionary<Dictionary<string, string>, bool>();
            internal readonly Dictionary<I2rElement, bool> Trees = new Dictionary<I2rElement, bool>();
            internal bool In(string text) { return text.Length > 0 && text.IndexOf(Text, StringComparison.OrdinalIgnoreCase) >= 0; }
        }

        private readonly List<Word> words;

        internal Finder(string search)
        {
            words = Parts(search).Select(text => new Word { Text = text }).ToList();
        }

        internal bool Empty { get { return words.Count == 0; } }

        private static IEnumerable<string> Parts(string search)
        {
            string[] pieces = (search ?? "").Split('"');
            for (int index = 0; index < pieces.Length; index++)
            {
                // Between a pair of quotes.
                if (index % 2 == 1) { if (pieces[index].Trim().Length > 0) yield return pieces[index].Trim(); }
                else foreach (string word in pieces[index].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) yield return word;
            }
        }

        internal bool Finds(I2rElement element, string category)
        {
            foreach (Word word in words)
                if (!(word.In(element.Name) || word.In(element.Class) || word.In(element.TypeName) || word.In(element.ObjectType) || word.In(element.Description) ||
                      word.In(element.Material) || word.In(element.System) || word.In(category) || InTree(word, element.Above) || element.Sets.Any(set => InSet(word, set)))) return false;
            return true;
        }

        private static bool InSet(Word word, Dictionary<string, string> set)
        {
            if (!word.Sets.TryGetValue(set, out bool found)) word.Sets[set] = found = set.Values.Any(word.In);
            return found;
        }

        private static bool InTree(Word word, I2rElement above)
        {
            if (above == null) return false;
            if (!word.Trees.TryGetValue(above, out bool found))
            {
                word.Trees[above] = false; // a tree that goes round in a circle ends here
                word.Trees[above] = found = word.In(above.Name) || InTree(word, above.Above);
            }
            return found;
        }
    }
}
