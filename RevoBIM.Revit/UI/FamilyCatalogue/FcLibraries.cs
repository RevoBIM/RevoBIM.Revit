using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RevoBIM.Tools.FamilyCatalogue;

// Shared with the RevoBIM Family Catalogue app (RevoBIM.Catalogue\ compiles this file too): no Revit references.
namespace RevoBIM.UI.FamilyCatalogue
{
    // The user's libraries and the Settings window that keeps them: each is a repository folder under a name of the
    // user's own, with a logo if they attach one. The list's order is the order of the headings in the tree; the default
    // library (the first, unless another is set) is the one Home opens.
    public sealed partial class FcBrowser
    {
        private readonly Dictionary<string, ImageSource> logos = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A library's logo, read once; null when it has none or the picture cannot be read.</summary>
        private ImageSource LogoOf(FcLibrary lib)
        {
            string file = lib?.LogoFile();
            if (string.IsNullOrEmpty(file)) return null;
            ImageSource image;
            if (logos.TryGetValue(file, out image)) return image;
            try
            {
                image = File.Exists(file) ? Decode(File.ReadAllBytes(file)) : null;
            }
            catch (Exception err)
            {
                FcCore.Log("logo '" + file + "': " + err.Message);
                image = null;
            }
            logos[file] = image;
            return image;
        }

        /// <summary>The libraries were added to, renamed, reordered or removed: the window follows.</summary>
        private void LibrariesChanged()
        {
            if (library == null || !settings.Libraries.Contains(library)) OpenLibrary(settings.Default());
            else if (!string.Equals(AccLink.Resolve(library.Path), root, StringComparison.OrdinalIgnoreCase)) OpenLibrary(library);
            else
            {
                RebuildTree();
                ApplyFilter();
            }
            UpdateNav();
        }

        /// <summary>The Settings window, built but not shown (the app's snapshot check draws it).</summary>
        public Window SettingsWindow()
        {
            return FcSettingsUi.Build(Win.Resources, settings, library, LibrariesChanged, LogoOf, null, IntPtr.Zero);
        }

        private void OpenSettings()
        {
            FcSettingsUi.Build(Win.Resources, settings, library, LibrariesChanged, LogoOf, Win, IntPtr.Zero).ShowDialog();
        }
    }
}
