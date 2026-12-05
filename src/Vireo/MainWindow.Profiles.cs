using System.Windows;
using System.Windows.Media;
using Vireo.Services;

namespace Vireo;

// Profiles: separate browsers for separate parts of life (work, personal, a shared family PC...).
public partial class MainWindow
{
    internal Profile CurrentProfileInfo => Profiles.Find(App.ProfileId);

    /// <summary>The badge on the toolbar and the window's title say whose browser this is.</summary>
    internal void ShowProfile()
    {
        var p = CurrentProfileInfo;
        _bar.ProfileInitial = p.Name.Length > 0 ? p.Name[..1].ToUpperInvariant() : "?";
        _bar.ProfileColor = Css(UiKit.Brush("Surface3"));
        _bar.ProfileInk = Css((Color)ColorConverter.ConvertFromString(p.Color));
        _bar.ProfileTip = $"Profile: {p.Name}";
        QueueToolbar();
        if (!_private && !IsApp) Title = Profiles.All().Count > 1 || App.ProfileId.Length > 0 ? $"Vireo — {p.Name}" : "Vireo";
    }

    private void OnProfiles(object sender, RoutedEventArgs e) => ToggleDrawer("Profiles", ShowProfiles);
    internal void ShowProfiles()
    {
        _confirmRemoveProfile = null;
        _newProfileName = "";
        _newProfileColor = null;
        OpenPanel("Profiles", ProfilesPanelBody);
    }

    private string? _confirmRemoveProfile;
    private string _newProfileName = "";
    private string? _newProfileColor;

    /// <summary>
    /// Profiles: this one (rename, colour, a desktop shortcut), the others (open, shortcut, remove with a second click to
    /// confirm), and a new one. The old panel's measures: a page 20 px in with 24 below, cards of rows, 40 and 30 px badges.
    /// </summary>
    private IEnumerable<UiNode?> ProfilesPanelBody(Ui ui)
    {
        var all = Profiles.All();
        var me = all.First(p => p.Id == App.ProfileId);
        void Again() { ShowProfile(); RefreshPanel("Profiles"); }
        UiNode Shortcut(Profile p, bool icon)
        {
            void Make()
            {
                var made = Profiles.CreateShortcut(p);
                ShowToast(made is null ? "Shortcut" : "Shortcut on the desktop", made is null ? "Windows would not make one here." : $"Vireo - {p.Name}", null, isError: made is null);
            }
            return icon ? ui.IconButton(0xE8A7, Make, "Desktop shortcut", glyphSize: 13) : ui.Button("Create", Make);
        }
        string Letter(Profile p) => p.Name.Length > 0 ? p.Name[..1] : "?";

        var page = new List<UiNode?>
        {
            ui.Muted("Each profile is a separate browser: its own sign-ins and cookies, history, bookmarks, settings and extensions. Nothing is shared between them, so work and personal never mix."),
            ui.Heading("This window"),
            ui.Card(
                ui.Stack(
                    ui.Columns("auto minmax(0, 1fr)",
                        ui.Badge(Letter(me), me.Color, 40).Margin(0, 0, 12, 0),
                        ui.Input(me.Name, text =>
                        {
                            if (text.Trim().Length == 0 || text.Trim() == me.Name) return;
                            Profiles.Update(me with { Name = text });
                            Again();
                        }, max: 30, label: "Profile name")).With("align", "stretch").Margin(14, 12, 14, 6),
                    ui.Swatches(Profiles.Colors, me.Color, c => { Profiles.Update(me with { Color = c }); Again(); }).Margin(14, 2, 14, 12)),
                ui.Row("Desktop shortcut", "Opens this profile directly.", Shortcut(me, icon: false))),
        };

        var others = all.Where(p => p.Id != App.ProfileId).ToList();
        if (others.Count > 0)
        {
            page.Add(ui.Heading("Other profiles"));
            page.Add(ui.Card([.. others.Select(p =>
            {
                var confirming = _confirmRemoveProfile == p.Id;
                return ui.Columns("auto minmax(0, 1fr) auto",
                    ui.Badge(Letter(p), p.Color, 30).Margin(0, 0, 12, 0),
                    ui.Text(p.Name, 13.5, 500, trim: true).With("self", "center"),
                    ui.Across(
                        ui.Button("Open", () => Profiles.Launch(p.Id)).Margin(0, 0, 4, 0),
                        Shortcut(p, icon: true),
                        p.Id.Length > 0 ? ui.Button(confirming ? "Delete its data?" : "Remove", () =>
                        {
                            // Removing deletes the profile's data: a second click confirms.
                            if (_confirmRemoveProfile != p.Id) { _confirmRemoveProfile = p.Id; RefreshPanel("Profiles"); return; }
                            Profiles.Remove(p.Id);
                            _confirmRemoveProfile = null;
                            Again();
                        }, confirming ? "danger" : "ghost") : null)).Margin(14, 10, 10, 10);
            })]));
        }

        page.Add(ui.Heading("Add a profile"));
        var color = _newProfileColor ?? Profiles.Colors[all.Count % Profiles.Colors.Length];
        void Add()
        {
            var text = _newProfileName.Trim();
            if (text.Length == 0) return;
            var p = Profiles.Add(text, color);
            _newProfileName = "";
            _newProfileColor = null;
            Profiles.Launch(p.Id);
            Again();
        }
        page.Add(ui.Card(ui.Stack(
            ui.Text("Name", 12, color: "Text2").Margin(0, 0, 0, 6),
            ui.Input(_newProfileName, text => { _newProfileName = text; }, max: 30, label: "New profile's name", enter: _ => Add()),
            ui.Swatches(Profiles.Colors, color, c => _newProfileColor = c).Margin(0, 12, 0, 0),
            ui.Button("Add and open", Add, "primary").With("self", "flex-start").Margin(0, 12, 0, 0)).Margin(14, 12, 14, 14)));

        yield return ui.Scroll([.. page]).Padding(20, 0, 20, 24);
    }
}
