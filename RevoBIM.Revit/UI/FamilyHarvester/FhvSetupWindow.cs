using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.UI;
using RevoBIM.Tools.FamilyHarvester;
using RevoBIM.Tools.FamilyThumbnail;
using RevoBIM.UI.FamilyThumbnail;

using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.FamilyHarvester
{
    /// <summary>
    /// Family Harvester's setup: shown the first time the tool runs (no repository yet) and from the Setup button after that.
    /// The repository and the delete warning are the harvester's own (family_harvester.json); the stamp parameters and the
    /// thumbnail look are Family Thumbnail's settings, read fresh and written back field by field so nothing else in that
    /// file is disturbed. A secondary dialog: no logo easter egg.
    /// </summary>
    internal sealed class FhvSetupWindow : FtChromeWindow
    {
        private const string Layout = "RevoBIM.UI.FamilyHarvester.Layouts.SetupWindow.xaml";

        private readonly FhvSettings settings;
        private bool saved;

        private FhvSetupWindow(UIApplication uiapp, FhvSettings settings, FtSettings thumb, bool firstRun)
            : base(uiapp, Layout, thumb.ThemeMode, false, FhvCore.Version)
        {
            this.settings = settings;
            if (firstRun)
                Get<TextBlock>("tbIntro").Text = "Welcome to Family Harvester. Before the first harvest, set where the families go and how each one "
                                                 + "is stamped and pictured. You can come back here with the Setup button.";

            Get<TextBox>("tbRepoPath").Text = settings.RepositoryPath ?? "";
            Get<TextBox>("tbDeletePercent").Text = Math.Round(settings.LargeDeleteFraction * 100).ToString(CultureInfo.InvariantCulture);
            Get<TextBox>("tbCompanyPrefix").Text = settings.CompanyPrefix ?? "";
            Get<TextBox>("tbExcludePrefix").Text = settings.ExcludePrefix ?? "";
            Get<TextBox>("tbCreator").Text = thumb.CreatorValue;
            Get<TextBox>("tbParamCreator").Text = thumb.ParamCreator;
            Get<TextBox>("tbParamRevision").Text = thumb.ParamRevision;
            Get<TextBox>("tbParamDate").Text = thumb.ParamDate;
            Get<TextBox>("tbSharedFile").Text = thumb.SharedFile;
            Get<TextBox>("tbViewName").Text = thumb.ViewName;
            Fill("cbView", FtCore.ViewTypes3D, thumb.D3View);
            Fill("cbStyle", FtCore.DisplayStyles, thumb.D3Style);
            Fill("cbDetail", FtCore.DetailLevels, thumb.D3Detail);

            Get<Button>("btnBrowseRepo").Click += (a, b) =>
            {
                string picked = FhvWindow.PickFolder(Get<TextBox>("tbRepoPath").Text.Trim());
                if (picked != null) Get<TextBox>("tbRepoPath").Text = picked;
            };
            Get<Button>("btnBrowseShared").Click += (a, b) => BrowseShared();
            Get<Button>("btnSave").Click += (a, b) => OnSave();
            Get<Button>("btnCancel").Click += (a, b) => Win.Close();
        }

        private void Fill(string name, string[] choices, string current)
        {
            var combo = Get<ComboBox>(name);
            foreach (string choice in choices) combo.Items.Add(choice);
            combo.SelectedItem = Array.IndexOf(choices, current) >= 0 ? current : choices[0];
        }

        private void BrowseShared()
        {
            using (var dialog = new System.Windows.Forms.OpenFileDialog
                   {
                       Title = "Choose the shared parameter file",
                       Filter = "Shared parameter file (*.txt)|*.txt|All files (*.*)|*.*",
                       CheckFileExists = true,
                   })
            {
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) Get<TextBox>("tbSharedFile").Text = dialog.FileName;
            }
        }

        private void Fail(string message)
        {
            Get<TextBlock>("tbStatus").Text = message;
        }

        private void OnSave()
        {
            string repo = Get<TextBox>("tbRepoPath").Text.Trim().Trim('"');
            if (repo.Length == 0) { Fail("Choose the repository folder."); return; }
            if (!Path.IsPathRooted(repo)) { Fail("The repository must be a full path, such as C:\\... or a mapped drive."); return; }

            double percent;
            if (!double.TryParse(Get<TextBox>("tbDeletePercent").Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out percent)
                || percent < 1 || percent > 100)
            {
                Fail("The delete warning must be a number from 1 to 100.");
                return;
            }

            string companyPrefix = Get<TextBox>("tbCompanyPrefix").Text.Trim();
            string excludePrefix = Get<TextBox>("tbExcludePrefix").Text.Trim();
            if (companyPrefix.Length > 0 && excludePrefix.Length > 0
                && companyPrefix.StartsWith(excludePrefix, StringComparison.OrdinalIgnoreCase))
            {
                Fail("The company prefix starts with the never-harvest prefix, so no company family could be harvested.");
                return;
            }

            string creator = Get<TextBox>("tbParamCreator").Text.Trim();
            string revision = Get<TextBox>("tbParamRevision").Text.Trim();
            string date = Get<TextBox>("tbParamDate").Text.Trim();
            if (creator.Length == 0 || revision.Length == 0 || date.Length == 0) { Fail("Give all three stamp parameters a name."); return; }
            if (string.Equals(creator, revision, StringComparison.OrdinalIgnoreCase) || string.Equals(creator, date, StringComparison.OrdinalIgnoreCase)
                || string.Equals(revision, date, StringComparison.OrdinalIgnoreCase))
            {
                Fail("The three stamp parameters must have different names.");
                return;
            }

            string shared = Get<TextBox>("tbSharedFile").Text.Trim().Trim('"');
            if (shared.Length > 0 && !File.Exists(shared)) { Fail("The shared parameter file was not found. Leave it blank for the built-in one."); return; }

            string viewName = Get<TextBox>("tbViewName").Text.Trim();
            if (viewName.Length == 0) { Fail("Give the thumbnail view a name."); return; }

            try
            {
                Directory.CreateDirectory(repo); // a new folder is made here, so a typed path works too
            }
            catch (Exception err)
            {
                Fail("The repository folder could not be made: " + err.Message);
                return;
            }

            settings.RepositoryPath = repo;
            settings.LargeDeleteFraction = percent / 100.0;
            settings.CompanyPrefix = companyPrefix;
            settings.ExcludePrefix = excludePrefix;
            settings.Save();

            try
            {
                FtSettings thumb = FtSettings.Load(); // fresh, so only these fields change
                thumb.CreatorValue = Get<TextBox>("tbCreator").Text.Trim();
                thumb.ParamCreator = creator;
                thumb.ParamRevision = revision;
                thumb.ParamDate = date;
                thumb.SharedFile = shared;
                thumb.ViewName = viewName;
                thumb.D3View = (string)Get<ComboBox>("cbView").SelectedItem;
                thumb.D3Style = (string)Get<ComboBox>("cbStyle").SelectedItem;
                thumb.D3Detail = (string)Get<ComboBox>("cbDetail").SelectedItem;
                thumb.Save();
            }
            catch (Exception err)
            {
                FtCore.Swallowed("harvester.setup.save_thumbnail", err);
                Fail("The stamp and thumbnail settings could not be saved: " + err.Message);
                return;
            }

            FhvCore.Log("setup saved: company prefix '" + companyPrefix + "' never-harvest prefix '" + excludePrefix + "' | repository '" + repo + "' delete warning " + percent.ToString(CultureInfo.InvariantCulture) + "% | parameters "
                        + creator + ", " + revision + ", " + date + " | shared file '" + shared + "' | view '" + viewName + "'");
            saved = true;
            Win.Close();
        }

        /// <summary>True when Save was pressed. settings is changed in place; Family Thumbnail's settings are on disk.</summary>
        public static bool Open(UIApplication uiapp, FhvSettings settings, bool firstRun, Window owner)
        {
            var window = new FhvSetupWindow(uiapp, settings, FtSettings.Load(), firstRun);
            window.Show(owner);
            return window.saved;
        }
    }
}
