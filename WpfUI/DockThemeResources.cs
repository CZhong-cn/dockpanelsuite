using System;
using System.Windows;

namespace DockPanelSuite.Wpf
{
    /// <summary>Resource keys are public so applications can override the docking chrome.</summary>
    public static class DockThemeResources
    {
        /// <summary>Independent workspaces retain the compact dark defaults when the host supplies no theme.</summary>
        public static void FollowCompactTheme(DockWorkspace workspace)
        {
            const string key = "Dps.CompactTheme";
            if (Application.Current?.TryFindResource(key) is DockTheme)
                workspace.SetResourceReference(DockWorkspace.ThemeProperty, key);
            else
                workspace.Theme = DockTheme.GreenDark;
        }

        public static ResourceDictionary Create(DockTheme theme)
        {
            if (!Enum.IsDefined(typeof(DockTheme), theme)) throw new ArgumentOutOfRangeException(nameof(theme));
            return new ResourceDictionary
            {
                Source = new Uri($"/WpfUI;component/Themes/{theme}.xaml", UriKind.Relative)
            };
        }
    }
}
