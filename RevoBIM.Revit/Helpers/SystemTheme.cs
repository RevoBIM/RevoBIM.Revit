using System;
using System.Windows.Threading;
using Microsoft.Win32;

namespace RevoBIM.Helpers
{
    /// <summary>
    /// The Windows light / dark setting for apps (Settings, Personalisation, Colours, "Choose your mode").
    /// Every tool's Auto theme follows this, not Revit's canvas or ribbon theme; those are only asked
    /// when Windows does not answer.
    /// </summary>
    public static class SystemTheme
    {
        private const string Personalize = "Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize";

        /// <summary>True for dark, false for light, null when Windows will not say (the value is missing or unreadable).</summary>
        public static bool? IsDark()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(Personalize))
                {
                    object value = key == null ? null : key.GetValue("AppsUseLightTheme");
                    if (value == null) return null;
                    return Convert.ToInt32(value) == 0;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>"dark", "light", or null when Windows will not say.</summary>
        public static string Name()
        {
            bool? dark = IsDark();
            if (dark == null) return null;
            return dark.Value ? "dark" : "light";
        }

        /// <summary>
        /// Calls <paramref name="changed"/> on the calling (UI) thread whenever Windows switches between light and dark.
        /// Dispose the result to stop. Call from the UI thread.
        /// </summary>
        public static IDisposable Watch(Action changed)
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            bool? last = IsDark();
            UserPreferenceChangedEventHandler handler = (sender, args) =>
            {
                try
                {
                    dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            bool? now = IsDark();
                            if (now == last) return;
                            last = now;
                            changed();
                        }
                        catch (Exception)
                        {
                        }
                    }));
                }
                catch (Exception)
                {
                }
            };
            SystemEvents.UserPreferenceChanged += handler;
            return new Watcher(handler);
        }

        private sealed class Watcher : IDisposable
        {
            private UserPreferenceChangedEventHandler handler;

            public Watcher(UserPreferenceChangedEventHandler handler)
            {
                this.handler = handler;
            }

            public void Dispose()
            {
                if (handler == null) return;
                try { SystemEvents.UserPreferenceChanged -= handler; } catch (Exception) { }
                handler = null;
            }
        }
    }
}
