using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Gooner.Core.App;
using Gooner.Core.Callouts;
using Gooner.Core.Characters;
using Gooner.Core.Data;
using Gooner.Core.Devices;
using Gooner.Core.Localization;
using Gooner.Core.Logging;
using Gooner.Core.Panels;
using Gooner.Core.Settings;
using Gooner.Core.Tests.Support;
using Gooner.Core.Timing;

namespace Gooner.Core.Tests.Panels;

// Export and import of the settings (Settings panel, the user's design): the file is the Settings
// panel's draft under the keys settings.json has for it, never the folder of the user's own
// characters, one of their own figures or the Intiface address; an import only fills the draft,
// value by value, and what it cannot use it says so and leaves as it was. Save applies it as any
// other change.
public sealed class SettingsTransferTests : IDisposable
{
    private const string Format = "goonerapp-settings";

    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("gooner-settings-transfer-");
    private readonly FrameClock _clock = new(1_800_000_000.0);
    private readonly List<GoonerApp> _apps = [];
    private readonly JsonSettingsStore _settings;
    private readonly GoonerApp _app;
    private SettingsForm? _form;

    public SettingsTransferTests()
    {
        // Two figures "bundled" with this app, so a character choice can be exported and imported.
        var characters = Directory.CreateDirectory(Path.Combine(_tmp.FullName, "characters"));
        File.WriteAllBytes(Path.Combine(characters.FullName, "a.vrm"), [0]);
        File.WriteAllBytes(Path.Combine(characters.FullName, "b.vrm"), [0]);
        (_app, _settings) = NewApp("data", deviceOutput: false);
    }

    public void Dispose()
    {
        foreach (var app in _apps) app.Close();
        L10n.Use(null);
        AppLog.Configure(false, null);
        _tmp.Delete(recursive: true);
    }

    private (GoonerApp App, JsonSettingsStore Settings) NewApp(string dataName, bool deviceOutput)
    {
        var data = new UserDataStore(Path.Combine(_tmp.FullName, dataName));
        var settings = new JsonSettingsStore(data);
        var app = new GoonerApp(new FakeStage(), _clock, new GoonerAppOptions
        {
            Settings = settings,
            DataStore = data,
            CalloutDir = Repo.PathTo(Path.Combine("res", "callouts")),
            LocaleDir = Repo.PathTo(Path.Combine("res", "locales")),
            CharacterDir = Path.Combine(_tmp.FullName, "characters"),
            Random = new ScriptedRandom(1),
            DeviceOutput = deviceOutput,
        });
        _apps.Add(app);
        return (app, settings);
    }

    private (GoonerApp App, JsonSettingsStore Settings) DeviceApp() => NewApp("device-data", deviceOutput: true);

    private SettingsForm Form => _form ??= new SettingsForm(_app);

    // A folder of the user's own models with one in it, under a name no setting could hold by chance.
    private string OwnModels()
    {
        var own = Directory.CreateDirectory(Path.Combine(_tmp.FullName, "private-figures-qx7"));
        File.WriteAllBytes(Path.Combine(own.FullName, "secret-model-qx7.vrm"), [0]);
        return own.FullName;
    }

    // --- helpers ---

    // A settings file as the app writes it, holding the given values (each given as JSON text).
    private static string FileWith(params (string Key, string Json)[] settings) => FileWith(1, settings);

    private static string FileWith(int version, params (string Key, string Json)[] settings)
    {
        var values = new JsonObject();
        foreach (var (key, json) in settings) values[key] = JsonNode.Parse(json);
        return new JsonObject { ["format"] = Format, ["version"] = version, ["settings"] = values }.ToJsonString();
    }

    private static JsonObject SettingsOf(string exported) => JsonNode.Parse(exported)!.AsObject()["settings"]!.AsObject();

    // Everything the draft holds, as text: what the panel shows.
    private static Dictionary<string, string> Draft(SettingsForm form)
    {
        var inv = CultureInfo.InvariantCulture;
        var draft = new Dictionary<string, string>
        {
            ["ui_language"] = form.UiLanguage,
            ["language"] = form.Language,
            ["character_folder"] = form.CharacterFolder ?? "",
        };
        foreach (var (name, number) in form.Numbers) draft[$"number/{name}"] = number.Value.ToString("R", inv);
        foreach (var (name, toggle) in form.Toggles) draft[$"toggle/{name}"] = toggle.Value.ToString(inv);
        foreach (var (name, choice) in form.Choices) draft[$"choice/{name}"] = choice.Value;
        foreach (var (name, on) in form.Rhythms) draft[$"rhythm/{name}"] = on.ToString(inv);
        foreach (var (name, on) in form.Tones) draft[$"tone/{name}"] = on.ToString(inv);
        if (form.Device is { } device)
        {
            draft["device/min"] = Math.Round(device.MinimumPercent, 6).ToString("R", inv);
            draft["device/max"] = Math.Round(device.MaximumPercent, 6).ToString("R", inv);
            draft["device/server"] = device.Server;
            draft["device/enabled"] = device.Enabled.ToString(inv);
        }
        return draft;
    }

    private static void AssertSameDraft(Dictionary<string, string> expected, Dictionary<string, string> actual) =>
        Assert.Equal(
            expected.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"),
            actual.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));

    private static T Next<T>(IReadOnlyList<T> options, T current)
    {
        var index = options.ToList().IndexOf(current);
        return options[(index + 1) % options.Count];
    }

    // Every value of the draft moved to another one.
    private static void ChangeEverything(SettingsForm form)
    {
        foreach (var number in form.Numbers.Values) number.Value = number.Value == number.Max ? number.Min : number.Max;
        foreach (var toggle in form.Toggles.Values) toggle.Value = !toggle.Value;
        foreach (var choice in form.Choices.Values) choice.Value = Next(choice.Options.Select(o => o.Value).ToList(), choice.Value);
        foreach (var (name, on) in form.Rhythms.ToList()) form.SetRhythm(name, !on);
        foreach (var (name, on) in form.Tones.ToList()) form.SetTone(name, !on);
        form.Language = Next(form.Languages, form.Language);
        form.UiLanguage = Next(form.UiLanguages.Select(o => o.Value).ToList(), form.UiLanguage);
    }

    // Some rhythms and some tones ticked, not all and not none: a selection worth carrying over.
    private static void TickEveryOther(SettingsForm form)
    {
        var i = 0;
        foreach (var name in form.Rhythms.Keys.ToList()) form.SetRhythm(name, i++ % 2 == 0);
        i = 0;
        foreach (var tone in form.Tones.Keys.ToList()) form.SetTone(tone, i++ % 2 == 1);
    }

    private static Dictionary<string, string> Stored(JsonSettingsStore settings) =>
        settings.Keys.ToDictionary(key => key, key => settings.Value(key)?.ToJsonString() ?? "null");

    // --- the file ---

    [Fact]
    public void the_file_names_its_format_and_version_and_holds_the_settings()
    {
        var text = Form.Export();

        var file = JsonNode.Parse(text)!.AsObject();
        Assert.Equal(["format", "settings", "version"], file.Select(kv => kv.Key).Order(StringComparer.Ordinal));
        Assert.Equal(Format, file["format"]!.GetValue<string>());
        Assert.Equal(1, file["version"]!.GetValue<int>());
        Assert.IsType<JsonObject>(file["settings"]);
        // Indented, so it can be read and edited by hand.
        Assert.Contains('\n', text);
    }

    // So the file reads like settings.json: the same keys, the same values, for everything the panel
    // shows - and nothing else. Checked against what Apply writes, so a setting added to the form is
    // exported without anyone remembering to.
    [Fact]
    public void the_file_holds_what_apply_stores_under_the_same_keys()
    {
        Form.Numbers["min_pause_dur"].Value = 7;
        Form.Numbers["min_dur"].Value = 2.5;
        Form.Choices["note_track"].Value = "ring";
        Form.Choices["character"].Value = "b.vrm";
        TickEveryOther(Form);
        _settings.Clear();
        Assert.True(Form.Apply());
        var stored = _settings.Keys.Where(key => key != "Character/folder").ToList();

        var exported = SettingsOf(Form.Export());

        Assert.Equal(stored.Order(StringComparer.Ordinal), exported.Select(kv => kv.Key).Order(StringComparer.Ordinal));
        string[] lists = ["BeatHandler/selected_beat_patterns", "CalloutHandler/selected_tones"];
        foreach (var key in stored.Except(lists))
            Assert.True(_settings.Value(key)!.ToJsonString() == exported[key]?.ToJsonString(), $"{key}: stored {_settings.Value(key)!.ToJsonString()}, exported {exported[key]?.ToJsonString()}");
        foreach (var key in lists)
        {
            Assert.Equal(
                _settings.Value(key)!.AsArray().Select(n => n!.GetValue<string>()).Order(StringComparer.Ordinal),
                exported[key]!.AsArray().Select(n => n!.GetValue<string>()).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void integer_settings_are_written_as_integers()
    {
        var exported = SettingsOf(Form.Export());

        foreach (var number in Form.Numbers.Values.Where(n => n.IsInt))
        {
            var text = exported[$"{number.Group}/{number.Name}"]!.ToJsonString();
            Assert.True(int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _), $"{number.Name}: {text}");
        }
    }

    // What the panel shows, saved or not.
    [Fact]
    public void the_export_is_the_draft_as_it_is_now()
    {
        Form.Numbers["min_dur"].Value = 3.7;
        Form.Choices["censor"].Value = "mosaic";
        Form.UiLanguage = "fr";

        var exported = SettingsOf(Form.Export());

        Assert.Equal(3.7, exported["GoonerApp/min_dur"]!.GetValue<double>());
        Assert.Equal("mosaic", exported["Look/censor"]!.GetValue<string>());
        Assert.Equal("fr", exported["Ui/language"]!.GetValue<string>());
        Assert.NotEqual(3.7, _settings.GetDouble("GoonerApp/min_dur", 0));
    }

    [Fact]
    public void a_bundled_figure_or_none_is_in_the_file()
    {
        Form.Choices["character"].Value = "b.vrm";
        Assert.Equal("b.vrm", SettingsOf(Form.Export())["Character/file"]!.GetValue<string>());

        Form.Choices["character"].Value = CharacterChoice.None;
        Assert.Equal(CharacterChoice.None, SettingsOf(Form.Export())["Character/file"]!.GetValue<string>());
    }

    // The folder says where the user's own models live, and one of their own figures names their
    // model and means nothing without that folder: neither leaves the machine in a file.
    [Fact]
    public void the_own_folder_and_an_own_figure_are_never_in_the_file()
    {
        var own = OwnModels();
        _app.Character.ChooseFolder(own);
        _app.Character.Choose("own/secret-model-qx7.vrm");

        var text = Form.Export();

        var exported = SettingsOf(text);
        Assert.False(exported.ContainsKey("Character/folder"));
        Assert.False(exported.ContainsKey("Character/file"));
        Assert.DoesNotContain("private-figures-qx7", text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-model-qx7", text, StringComparison.Ordinal);
    }

    [Fact]
    public void an_own_figure_picked_in_the_draft_is_not_in_the_file_either()
    {
        Form.SetCharacterFolder(OwnModels());
        Form.Choices["character"].Value = "own/secret-model-qx7.vrm";

        var text = Form.Export();

        Assert.False(SettingsOf(text).ContainsKey("Character/file"));
        Assert.DoesNotContain("private-figures-qx7", text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-model-qx7", text, StringComparison.Ordinal);
    }

    // The stroke range is the device tab's to carry over; the address and whether output is on never.
    [Fact]
    public void with_a_device_the_file_holds_its_stroke_range_and_never_its_address()
    {
        var (app, _) = DeviceApp();
        app.Intiface!.Controller.Configure(false, "ws://127.0.0.1:1", 0.25, 0.75);
        var form = new SettingsForm(app);
        form.Device!.MinimumPercent = 10;
        form.Device.MaximumPercent = 90;
        form.Device.Server = "ws://127.0.0.1:2";

        var text = form.Export();

        var exported = SettingsOf(text);
        Assert.Equal(
            ["IntifaceController/max_position", "IntifaceController/min_position"],
            exported.Select(kv => kv.Key).Where(key => key.StartsWith("IntifaceController/", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Equal(0.1, exported["IntifaceController/min_position"]!.GetValue<double>(), 9);
        Assert.Equal(0.9, exported["IntifaceController/max_position"]!.GetValue<double>(), 9);
        Assert.DoesNotContain("127.0.0.1", text, StringComparison.Ordinal);
    }

    // With a device tab the file holds exactly what Apply writes plus the stroke range.
    [Fact]
    public void with_a_device_the_keys_are_applys_and_the_stroke_range()
    {
        var (app, settings) = DeviceApp();
        var form = new SettingsForm(app);
        settings.Clear();
        Assert.True(form.Apply());
        var expected = settings.Keys.Where(key => key != "Character/folder")
            .Append("IntifaceController/min_position").Append("IntifaceController/max_position");

        var exported = SettingsOf(form.Export());

        Assert.Equal(expected.Order(StringComparer.Ordinal), exported.Select(kv => kv.Key).Order(StringComparer.Ordinal));
    }

    // --- refused outright ---

    [Theory]
    [InlineData("")]
    [InlineData("not json at all")]
    [InlineData("{\"format\": \"goonerapp-settings\", \"version\": 1, \"settings\": {")]
    [InlineData("[1, 2]")]
    [InlineData("\"goonerapp-settings\"")]
    [InlineData("null")]
    [InlineData("{\"version\": 1, \"settings\": {\"GoonerApp/min_dur\": 5.5}}")]
    [InlineData("{\"format\": \"something-else\", \"version\": 1, \"settings\": {\"GoonerApp/min_dur\": 5.5}}")]
    [InlineData("{\"format\": 1, \"version\": 1, \"settings\": {\"GoonerApp/min_dur\": 5.5}}")]
    [InlineData("{\"format\": \"goonerapp-settings\", \"settings\": {\"GoonerApp/min_dur\": 5.5}}")]
    [InlineData("{\"format\": \"goonerapp-settings\", \"version\": 0, \"settings\": {\"GoonerApp/min_dur\": 5.5}}")]
    [InlineData("{\"format\": \"goonerapp-settings\", \"version\": -1, \"settings\": {\"GoonerApp/min_dur\": 5.5}}")]
    [InlineData("{\"format\": \"goonerapp-settings\", \"version\": 1.5, \"settings\": {\"GoonerApp/min_dur\": 5.5}}")]
    [InlineData("{\"format\": \"goonerapp-settings\", \"version\": \"1\", \"settings\": {\"GoonerApp/min_dur\": 5.5}}")]
    [InlineData("{\"format\": \"goonerapp-settings\", \"version\": null, \"settings\": {\"GoonerApp/min_dur\": 5.5}}")]
    [InlineData("{\"format\": \"goonerapp-settings\", \"version\": 1}")]
    [InlineData("{\"format\": \"goonerapp-settings\", \"version\": 1, \"settings\": null}")]
    [InlineData("{\"format\": \"goonerapp-settings\", \"version\": 1, \"settings\": [{\"GoonerApp/min_dur\": 5.5}]}")]
    [InlineData("{\"format\": \"goonerapp-settings\", \"version\": 1, \"settings\": \"GoonerApp/min_dur\"}")]
    // crafted: a key twice, at the top or among the settings
    [InlineData("{\"format\": \"goonerapp-settings\", \"format\": \"goonerapp-settings\", \"version\": 1, \"settings\": {\"GoonerApp/min_dur\": 5.5}}")]
    [InlineData("{\"format\": \"goonerapp-settings\", \"version\": 1, \"version\": 1, \"settings\": {\"GoonerApp/min_dur\": 5.5}}")]
    [InlineData("{\"format\": \"goonerapp-settings\", \"version\": 1, \"settings\": {\"GoonerApp/min_dur\": 5.5, \"GoonerApp/min_dur\": 3.5}}")]
    // crafted: an escaped lone surrogate, which is no text at all
    [InlineData("{\"format\": \"goonerapp-settings\", \"version\": 1, \"settings\": {\"GoonerApp/min_dur\": 3.5, \"BeatHandler/selected_beat_patterns\": [\"\\ud800\"]}}")]
    [InlineData("{\"format\": \"goonerapp-settings\", \"version\": 1, \"settings\": {\"GoonerApp/min_dur\": 3.5, \"Look/\\udc00\": \"ring\"}}")]
    [InlineData("{\"format\": \"goonerapp-\\ud800settings\", \"version\": 1, \"settings\": {\"GoonerApp/min_dur\": 3.5}}")]
    public void what_is_not_a_settings_file_is_refused_and_changes_nothing(string json)
    {
        Form.Numbers["min_dur"].Value = 1.2;
        Form.SetTone("shy", true);
        var before = Draft(Form);
        var changes = Form.Changes;

        var result = Form.Import(json);

        Assert.False(result.Read);
        Assert.Equal(Form.Import("nonsense").Problems, result.Problems);
        Assert.False(string.IsNullOrWhiteSpace(Assert.Single(result.Problems)));
        AssertSameDraft(before, Draft(Form));
        Assert.Equal(changes, Form.Changes);
    }

    // --- read ---

    [Fact]
    public void a_file_of_a_newer_version_is_read_for_what_is_understood()
    {
        var json = """
            {
              "format": "goonerapp-settings",
              "version": 2,
              "something_new": {"a": 1},
              "settings": {"GoonerApp/min_dur": 5.5, "Future/feature": [1, 2, 3]}
            }
            """;

        var result = Form.Import(json);

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        Assert.Equal(5.5, Form.Numbers["min_dur"].Value);
    }

    // From a newer app, or left out on purpose: not a problem worth telling anyone about.
    [Fact]
    public void keys_the_form_does_not_know_are_ignored_silently()
    {
        var before = Draft(Form);

        var result = Form.Import(FileWith(
            ("Future/feature", "true"),
            ("GoonerApp/no_such_setting", "3"),
            ("Window/maximized", "true"),
            ("Logging/enabled", "true"),
            // No device tab on this app: its keys mean nothing here.
            ("IntifaceController/min_position", "0.4"),
            ("Look/note_track", "\"stream\"")));

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        before["choice/note_track"] = "stream";
        AssertSameDraft(before, Draft(Form));
    }

    // Only what the file holds changes: a key it lacks leaves the draft's value as it was, rhythms
    // and tones included.
    [Fact]
    public void what_the_file_does_not_hold_stays_as_the_draft_had_it()
    {
        TickEveryOther(Form);
        Form.Numbers["max_dur"].Value = 44;
        Form.UiLanguage = "de";
        var before = Draft(Form);

        var result = Form.Import(FileWith(("GoonerApp/min_dur", "5.5")));

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        before["number/min_dur"] = 5.5.ToString("R", CultureInfo.InvariantCulture);
        AssertSameDraft(before, Draft(Form));
    }

    // Export, change everything, import what was exported: the draft is what it was again.
    [Fact]
    public void an_exported_draft_comes_back_whole()
    {
        TickEveryOther(Form);
        ChangeEverything(Form);
        var exported = Form.Export();
        var expected = Draft(Form);
        ChangeEverything(Form);
        Assert.NotEqual(expected["number/min_dur"], Draft(Form)["number/min_dur"]);

        var result = Form.Import(exported);

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        AssertSameDraft(expected, Draft(Form));
    }

    [Fact]
    public void the_stroke_range_comes_back_whole()
    {
        var (app, _) = DeviceApp();
        var form = new SettingsForm(app);
        form.Device!.MinimumPercent = 10;
        form.Device.MaximumPercent = 90;
        var exported = form.Export();
        var expected = Draft(form);
        form.Device.MinimumPercent = 30;
        form.Device.MaximumPercent = 70;

        var result = form.Import(exported);

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        AssertSameDraft(expected, Draft(form));
    }

    [Fact]
    public void a_stroke_range_in_the_file_is_taken_as_fractions()
    {
        var (app, _) = DeviceApp();
        var form = new SettingsForm(app);

        var result = form.Import(FileWith(("IntifaceController/min_position", "0.3"), ("IntifaceController/max_position", "0.6")));

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        Assert.Equal(30, form.Device!.MinimumPercent, 6);
        Assert.Equal(60, form.Device.MaximumPercent, 6);
    }

    // The ends of a range are in it, and a whole number is a number like any other.
    [Fact]
    public void a_value_at_either_end_of_its_range_or_written_without_decimals_is_taken()
    {
        var result = Form.Import(FileWith(
            ("GoonerApp/min_dur", "0.1"),
            ("GoonerApp/max_dur", "60"),
            ("BeatHandler/pause_chance", "1"),
            ("BeatHandler/min_pause_dur", "1"),
            ("BeatHandler/max_pause_dur", "180"),
            ("BeatHandler/edge_cooldown_sec", "0")));

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        Assert.Equal(0.1, Form.Numbers["min_dur"].Value);
        Assert.Equal(60, Form.Numbers["max_dur"].Value);
        Assert.Equal(1, Form.Numbers["pause_chance"].Value);
        Assert.Equal(1, Form.Numbers["min_pause_dur"].Value);
        Assert.Equal(180, Form.Numbers["max_pause_dur"].Value);
        Assert.Equal(0, Form.Numbers["edge_cooldown_sec"].Value);
    }

    [Fact]
    public void languages_and_choices_in_the_file_are_taken()
    {
        var result = Form.Import(FileWith(
            ("CalloutHandler/selected_lang", "\"de\""),
            ("Ui/language", "\"fr\""),
            ("Look/color_scheme", "\"boudoir\""),
            ("MediaRatings/learning", "\"strong\""),
            ("Character/file", "\"b.vrm\""),
            ("BeatHandler/ramping_active", "false")));

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        Assert.Equal("de", Form.Language);
        Assert.Equal("fr", Form.UiLanguage);
        Assert.Equal("boudoir", Form.Choices["color_scheme"].Value);
        Assert.Equal("strong", Form.Choices["learning"].Value);
        Assert.Equal("b.vrm", Form.Choices["character"].Value);
        Assert.False(Form.Toggles["ramping_active"].Value);
    }

    // --- a value that cannot be used ---

    // Not taken over - not clamped, not rounded to an integer, not guessed at - and said so, naming
    // the setting. The rest of the file is taken as usual.
    [Theory]
    // wrong type
    [InlineData("GoonerApp/min_dur", "\"2\"")]
    [InlineData("GoonerApp/min_dur", "true")]
    [InlineData("GoonerApp/min_dur", "null")]
    [InlineData("GoonerApp/min_dur", "[2]")]
    [InlineData("BeatHandler/ramping_active", "\"true\"")]
    [InlineData("BeatHandler/ramping_active", "1")]
    [InlineData("Look/focus_wanders", "null")]
    [InlineData("Look/note_track", "2")]
    [InlineData("CalloutHandler/selected_lang", "3")]
    [InlineData("Ui/language", "false")]
    [InlineData("BeatHandler/selected_beat_patterns", "\"Standard Beat\"")]
    [InlineData("CalloutHandler/selected_tones", "{\"shy\": true}")]
    // a list with something in it that is not a name: none of the list is taken
    [InlineData("BeatHandler/selected_beat_patterns", "[1, \"Standard Beat\"]")]
    [InlineData("CalloutHandler/selected_tones", "[\"shy\", null]")]
    // out of range
    [InlineData("GoonerApp/min_dur", "60.5")]
    [InlineData("GoonerApp/min_dur", "0.05")]
    [InlineData("BeatHandler/pause_chance", "1.5")]
    [InlineData("BeatHandler/pause_chance", "-0.1")]
    [InlineData("BeatHandler/min_pause_dur", "0")]
    [InlineData("BeatHandler/edge_cooldown_sec", "901")]
    // not an integer for an integer setting
    [InlineData("BeatHandler/min_pause_dur", "7.5")]
    [InlineData("BeatHandler/edge_pause_dur", "12.25")]
    // not one of its options
    [InlineData("Look/note_track", "\"spiral\"")]
    [InlineData("Look/toy_color", "\"chartreuse\"")]
    [InlineData("MediaRatings/learning", "\"always\"")]
    [InlineData("Character/file", "\"Zazurona.vrm\"")]
    [InlineData("Character/file", "\"own/secret-model-qx7.vrm\"")]
    // a language this install does not have
    [InlineData("CalloutHandler/selected_lang", "\"xx\"")]
    [InlineData("Ui/language", "\"es\"")]
    public void a_value_that_cannot_be_used_is_left_as_it_was_and_named(string key, string json)
    {
        var before = Draft(Form);

        var result = Form.Import(FileWith((key, json), ("Look/color_scheme", "\"boudoir\"")));

        Assert.True(result.Read);
        Assert.Contains(key, Assert.Single(result.Problems), StringComparison.Ordinal);
        before["choice/color_scheme"] = "boudoir";
        AssertSameDraft(before, Draft(Form));
    }

    [Theory]
    [InlineData("IntifaceController/min_position", "1.5")]
    [InlineData("IntifaceController/min_position", "-0.1")]
    [InlineData("IntifaceController/max_position", "\"0.6\"")]
    public void a_stroke_end_that_cannot_be_used_is_left_as_it_was_and_named(string key, string json)
    {
        var (app, _) = DeviceApp();
        var form = new SettingsForm(app);
        var before = Draft(form);

        var result = form.Import(FileWith((key, json)));

        Assert.True(result.Read);
        Assert.Contains(key, Assert.Single(result.Problems), StringComparison.Ordinal);
        AssertSameDraft(before, Draft(form));
    }

    // --- rhythms and tones ---

    [Fact]
    public void the_rhythms_in_the_file_are_the_ones_ticked()
    {
        var names = Form.Rhythms.Keys.ToList();
        Assert.True(names.Count >= 3);
        var ticked = new[] { names[1], names[2] };

        var result = Form.Import(FileWith(("BeatHandler/selected_beat_patterns", new JsonArray([.. ticked.Select(n => (JsonNode)n)]).ToJsonString())));

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        foreach (var name in names) Assert.Equal(ticked.Contains(name), Form.Rhythms[name]);
    }

    // Someone else's custom pattern is not here: each such name is said, the rest is taken.
    [Fact]
    public void a_rhythm_not_known_here_is_left_out_and_named()
    {
        var result = Form.Import(FileWith(("BeatHandler/selected_beat_patterns", "[\"Standard Beat\", \"Groove Of Someone Else\", \"Another Stranger\"]")));

        Assert.True(result.Read);
        Assert.Equal(2, result.Problems.Count);
        Assert.Contains(result.Problems, p => p.Contains("Groove Of Someone Else", StringComparison.Ordinal));
        Assert.Contains(result.Problems, p => p.Contains("Another Stranger", StringComparison.Ordinal));
        foreach (var (name, on) in Form.Rhythms) Assert.Equal(name == "Standard Beat", on);
    }

    [Fact]
    public void the_tones_in_the_file_are_the_ones_ticked()
    {
        var result = Form.Import(FileWith(("CalloutHandler/selected_tones", "[\"shy\", \"dominant\"]")));

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        foreach (var (tone, on) in Form.Tones) Assert.Equal(tone is "shy" or "dominant", on);
    }

    [Fact]
    public void a_tone_not_known_here_is_left_out_and_named()
    {
        var result = Form.Import(FileWith(("CalloutHandler/selected_tones", "[\"shy\", \"no_such_tone\"]")));

        Assert.True(result.Read);
        Assert.Contains("no_such_tone", Assert.Single(result.Problems), StringComparison.Ordinal);
        foreach (var (tone, on) in Form.Tones) Assert.Equal(tone == "shy", on);
    }

    // --- taken over, then refused by Save as any such edit ---

    [Fact]
    public void a_minimum_above_its_maximum_is_taken_and_then_refused_by_save()
    {
        var result = Form.Import(FileWith(("GoonerApp/min_dur", "50"), ("GoonerApp/max_dur", "10")));

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        Assert.Equal(50, Form.Numbers["min_dur"].Value);
        Assert.Equal(10, Form.Numbers["max_dur"].Value);
        Assert.Equal("Slideshow duration: the minimum must not be higher than the maximum.", Form.ValidationError());
        Assert.False(Form.Apply());
    }

    [Fact]
    public void no_rhythm_at_all_is_taken_and_then_refused_by_save()
    {
        var result = Form.Import(FileWith(("BeatHandler/selected_beat_patterns", "[]")));

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        Assert.All(Form.Rhythms.Values, Assert.False);
        Assert.Equal("At least one rhythm has to stay active under 'Active Rhythms'.", Form.ValidationError());
        Assert.False(Form.Apply());
    }

    [Fact]
    public void a_stroke_range_turned_round_is_taken_and_then_refused_by_save()
    {
        var (app, _) = DeviceApp();
        var form = new SettingsForm(app);

        var result = form.Import(FileWith(("IntifaceController/min_position", "0.8"), ("IntifaceController/max_position", "0.2")));

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        Assert.Equal(80, form.Device!.MinimumPercent, 6);
        Assert.Equal(20, form.Device.MaximumPercent, 6);
        Assert.Contains("Stroke positions", form.ValidationError(), StringComparison.Ordinal);
        Assert.False(form.Apply());
    }

    // --- only the draft ---

    [Fact]
    public void an_import_counts_as_changes_not_yet_saved()
    {
        Assert.Equal(0, Form.Changes);
        var minDur = Form.Numbers["min_dur"].Value == 5 ? "6" : "5";

        Form.Import(FileWith(("GoonerApp/min_dur", minDur), ("Look/note_track", "\"tunnel\""), ("Ui/language", "\"de\"")));

        Assert.Equal(3, Form.Changes);
    }

    [Fact]
    public void importing_what_is_saved_is_no_change()
    {
        var result = Form.Import(Form.Export());

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        Assert.Equal(0, Form.Changes);
    }

    // Nothing is written and nothing reaches the live app until Save - closing the panel drops it.
    [Fact]
    public void an_import_writes_nothing_and_applies_nothing_until_save()
    {
        Form.Apply();
        var stored = Stored(_settings);
        var onDisk = File.Exists(_settings.Location) ? File.ReadAllText(_settings.Location) : null;
        var (minDur, track, lang, ui) = (_app.Player.MinDur, _app.Look.NoteTrack, _app.Callouts!.Lang, _app.UiLanguage.Language);

        var result = Form.Import(FileWith(
            ("GoonerApp/min_dur", "3.5"),
            ("Look/note_track", "\"tunnel\""),
            ("CalloutHandler/selected_lang", "\"de\""),
            ("Ui/language", "\"de\"")));

        Assert.True(result.Read);
        Assert.Equal(stored, Stored(_settings));
        Assert.Equal(onDisk, File.Exists(_settings.Location) ? File.ReadAllText(_settings.Location) : null);
        Assert.Equal((minDur, track, lang, ui), (_app.Player.MinDur, _app.Look.NoteTrack, _app.Callouts.Lang, _app.UiLanguage.Language));
        Assert.Equal("en", L10n.Language);

        Assert.True(Form.Apply());

        Assert.Equal(3.5, _app.Player.MinDur);
        Assert.Equal("tunnel", _settings.GetString("Look/note_track", ""));
        Assert.Equal("de", _app.UiLanguage.Language);
    }

    // Even a file that holds them - hand-edited, or from a build that wrote them - never picks the
    // folder of one's own models, an address to connect to, or switches device output on.
    [Fact]
    public void an_import_never_sets_the_own_folder_the_address_or_switches_output_on()
    {
        var (app, settings) = DeviceApp();
        var form = new SettingsForm(app);
        var own = OwnModels();

        var result = form.Import(FileWith(
            ("Character/folder", JsonValue.Create(own).ToJsonString()),
            ("IntifaceController/server_url", "\"ws://127.0.0.1:1\""),
            ("IntifaceController/enabled", "true"),
            ("IntifaceController/consent_acknowledged", "true")));

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        Assert.Null(form.CharacterFolder);
        Assert.Equal("", form.Device!.Server);
        Assert.False(form.Device.Enabled);

        Assert.True(form.Apply());
        Assert.Equal(DeviceStep.Done, form.Device.Apply());

        var controller = app.Intiface!.Controller;
        Assert.False(controller.Enabled);
        Assert.False(controller.HasWorker);
        Assert.Equal("", controller.ServerUrl);
        Assert.Null(app.Character.Folder);
        Assert.Equal("", settings.GetString("Character/folder", ""));
        Assert.False(IntifaceConsent.Acknowledged(settings));
    }

    // --- through a file ---

    [Fact]
    public void an_exported_file_is_the_export_and_imports_back()
    {
        var path = Path.Combine(_tmp.FullName, "GoonerApp-settings.json");
        TickEveryOther(Form);
        Form.Numbers["min_dur"].Value = 4.4;
        var expected = Draft(Form);

        Form.ExportFile(path);

        Assert.Equal(Form.Export(), File.ReadAllText(path, Encoding.UTF8));
        ChangeEverything(Form);
        var result = Form.ImportFile(path);
        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        AssertSameDraft(expected, Draft(Form));
    }

    [Fact]
    public void a_missing_file_is_refused()
    {
        var before = Draft(Form);

        var result = Form.ImportFile(Path.Combine(_tmp.FullName, "nowhere", "GoonerApp-settings.json"));

        Assert.False(result.Read);
        Assert.False(string.IsNullOrWhiteSpace(Assert.Single(result.Problems)));
        AssertSameDraft(before, Draft(Form));
    }

    [Fact]
    public void a_folder_is_no_file_and_is_refused()
    {
        var before = Draft(Form);

        var result = Form.ImportFile(_tmp.FullName);

        Assert.False(result.Read);
        Assert.False(string.IsNullOrWhiteSpace(Assert.Single(result.Problems)));
        AssertSameDraft(before, Draft(Form));
    }

    [Fact]
    public void a_file_another_program_holds_locked_is_refused()
    {
        var path = Path.Combine(_tmp.FullName, "locked.json");
        File.WriteAllText(path, FileWith(("GoonerApp/min_dur", "5.5")));
        var before = Draft(Form);

        SettingsImport result;
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            result = Form.ImportFile(path);

        Assert.False(result.Read);
        Assert.False(string.IsNullOrWhiteSpace(Assert.Single(result.Problems)));
        AssertSameDraft(before, Draft(Form));
    }

    [Fact]
    public void a_file_that_is_not_a_settings_file_is_refused()
    {
        var path = Path.Combine(_tmp.FullName, "holiday.json");
        File.WriteAllText(path, "{\"destination\": \"anywhere\"}");
        var before = Draft(Form);

        var result = Form.ImportFile(path);

        Assert.False(result.Read);
        Assert.Single(result.Problems);
        AssertSameDraft(before, Draft(Form));
    }

    // A settings file is a few kilobytes; anything over a mebibyte is not one, and is not read.
    [Fact]
    public void a_file_larger_than_a_mebibyte_is_refused()
    {
        var path = Path.Combine(_tmp.FullName, "huge.json");
        WritePadded(path, FileWith(("GoonerApp/min_dur", "5.5")), 1024 * 1024 + 1);
        var before = Draft(Form);

        var result = Form.ImportFile(path);

        Assert.False(result.Read);
        Assert.False(string.IsNullOrWhiteSpace(Assert.Single(result.Problems)));
        AssertSameDraft(before, Draft(Form));
    }

    [Fact]
    public void a_file_of_exactly_a_mebibyte_is_read()
    {
        var path = Path.Combine(_tmp.FullName, "large.json");
        WritePadded(path, FileWith(("GoonerApp/min_dur", "5.5")), 1024 * 1024);

        var result = Form.ImportFile(path);

        Assert.True(result.Read);
        Assert.Equal(5.5, Form.Numbers["min_dur"].Value);
    }

    // Valid JSON followed by spaces up to the given size in bytes.
    private static void WritePadded(string path, string json, int size)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        var padded = new byte[size];
        bytes.CopyTo(padded, 0);
        Array.Fill(padded, (byte)' ', bytes.Length, size - bytes.Length);
        File.WriteAllBytes(path, padded);
    }

    // Notepad starts a UTF-8 file with a byte order mark; the app's own file has none.
    [Fact]
    public void a_file_saved_with_a_byte_order_mark_is_read_and_an_export_has_none()
    {
        var path = Path.Combine(_tmp.FullName, "notepad.json");
        File.WriteAllText(path, FileWith(("GoonerApp/min_dur", "3.5")), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(path).Take(3));

        var result = Form.ImportFile(path);

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        Assert.Equal(3.5, Form.Numbers["min_dur"].Value);

        var exported = Path.Combine(_tmp.FullName, "exported.json");
        Form.ExportFile(exported);
        Assert.Equal((byte)'{', File.ReadAllBytes(exported)[0]);
    }

    // --- whole numbers, steps, and lists (decided after the first round) ---

    // 1.0 is a whole number written with a decimal point, in the version as in an integer setting.
    [Fact]
    public void a_whole_number_written_with_a_decimal_point_is_a_whole_number()
    {
        var result = Form.Import("""
            {"format": "goonerapp-settings", "version": 1.0, "settings": {"BeatHandler/min_pause_dur": 7.0}}
            """);

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        Assert.Equal(7, Form.Numbers["min_pause_dur"].Value);
    }

    // As a typed value is: put onto the slider's step (SliderSpec.Snap), and nothing to report.
    // Steps: min_dur 0.1, pause_chance 0.001, min_beat_dur 1, edge_pause_dur 5.
    [Fact]
    public void a_value_between_the_steps_goes_onto_the_step_as_a_typed_one_does()
    {
        var result = Form.Import(FileWith(
            ("GoonerApp/min_dur", "2.346"),
            ("BeatHandler/pause_chance", "0.1234"),
            ("BeatHandler/min_beat_dur", "1.4"),
            ("BeatHandler/edge_pause_dur", "12")));

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        Assert.Equal(2.3, Form.Numbers["min_dur"].Value);
        Assert.Equal(0.123, Form.Numbers["pause_chance"].Value);
        Assert.Equal(1, Form.Numbers["min_beat_dur"].Value);
        Assert.Equal(10, Form.Numbers["edge_pause_dur"].Value);
    }

    // --- a crafted file through ImportFile ---

    [Fact]
    public void a_file_with_a_key_twice_is_refused_through_a_file_too()
    {
        var path = Path.Combine(_tmp.FullName, "crafted.json");
        File.WriteAllText(path, "{\"format\": \"goonerapp-settings\", \"version\": 1, \"settings\": {\"GoonerApp/min_dur\": 3.5, \"GoonerApp/min_dur\": 2.5}}");
        var before = Draft(Form);

        var result = Form.ImportFile(path);

        Assert.False(result.Read);
        Assert.Equal(Form.Import("nonsense").Problems, result.Problems);
        AssertSameDraft(before, Draft(Form));
    }

    [Fact]
    public void a_file_with_a_lone_surrogate_is_refused_through_a_file_too()
    {
        var path = Path.Combine(_tmp.FullName, "surrogate.json");
        File.WriteAllText(path, "{\"format\": \"goonerapp-settings\", \"version\": 1, \"settings\": {\"CalloutHandler/selected_tones\": [\"shy\", \"\\ud800\"]}}");
        var before = Draft(Form);

        var result = Form.ImportFile(path);

        Assert.False(result.Read);
        Assert.Equal(Form.Import("nonsense").Problems, result.Problems);
        AssertSameDraft(before, Draft(Form));
    }

    // --- a long list of problems ---

    // A file from an install with a hundred custom rhythms: every one is a problem, but the panel
    // shows the first few and how many more there are.
    [Fact]
    public void a_long_list_of_problems_is_shown_as_its_first_lines_and_how_many_more()
    {
        var names = new JsonArray([.. Enumerable.Range(0, 120).Select(i => (JsonNode)$"Stranger {i}")]);

        var result = Form.Import(FileWith(("BeatHandler/selected_beat_patterns", names.ToJsonString())));

        Assert.True(result.Read);
        Assert.Equal(120, result.Problems.Count);
        var listed = result.Listed(10);
        Assert.Equal(11, listed.Count);
        Assert.Equal(result.Problems.Take(10), listed.Take(10));
        Assert.Contains("110", listed[10], StringComparison.Ordinal);
        Assert.Equal(result.Problems, result.Listed(120));
        Assert.Equal(result.Problems, result.Listed(500));
    }

    // A megabyte-long name never reaches the screen whole: cut, with an ellipsis, and the problem
    // still says which setting it is about.
    [Fact]
    public void a_very_long_name_is_cut_in_its_problem()
    {
        var name = new string('x', 5000);

        var result = Form.Import(FileWith(("CalloutHandler/selected_tones", new JsonArray("shy", name).ToJsonString())));

        Assert.True(result.Read);
        var problem = Assert.Single(result.Problems);
        Assert.True(problem.Length < 200, $"{problem.Length} characters");
        Assert.Contains("CalloutHandler/selected_tones", problem, StringComparison.Ordinal);
        Assert.Contains(name[..50], problem, StringComparison.Ordinal);
        Assert.DoesNotContain(name[..61], problem, StringComparison.Ordinal);
        Assert.True(problem.Contains('…', StringComparison.Ordinal) || problem.Contains("...", StringComparison.Ordinal), problem);
    }

    // --- values inside their ranges come back whole too ---

    [Fact]
    public void an_exported_draft_of_values_inside_their_ranges_comes_back_whole()
    {
        foreach (var number in Form.Numbers.Values) number.Value = number.Slider.At(0.37);
        Assert.Contains(Form.Numbers.Values, n => n.Value != Math.Round(n.Value));
        var exported = Form.Export();
        var expected = Draft(Form);
        ChangeEverything(Form);

        var result = Form.Import(exported);

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        AssertSameDraft(expected, Draft(Form));
    }

    [Fact]
    public void a_stroke_range_inside_its_bounds_comes_back_whole()
    {
        var (app, _) = DeviceApp();
        var form = new SettingsForm(app);
        form.Device!.MinimumPercent = 23.5;
        form.Device.MaximumPercent = 61.2;
        var exported = form.Export();
        var expected = Draft(form);
        form.Device.MinimumPercent = 30;
        form.Device.MaximumPercent = 70;

        var result = form.Import(exported);

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        AssertSameDraft(expected, Draft(form));
    }

    // One of the user's own figures is one of the choice's options while the draft has its folder.
    [Fact]
    public void an_own_figure_in_the_file_is_taken_when_the_drafts_folder_has_it()
    {
        Form.SetCharacterFolder(OwnModels());

        var result = Form.Import(FileWith(("Character/file", "\"own/secret-model-qx7.vrm\"")));

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        Assert.Equal("own/secret-model-qx7.vrm", Form.Choices["character"].Value);
    }

    [Fact]
    public void an_own_figure_in_the_file_is_taken_when_the_applied_folder_has_it()
    {
        _app.Character.ChooseFolder(OwnModels());

        var result = Form.Import(FileWith(("Character/file", "\"own/secret-model-qx7.vrm\"")));

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        Assert.Equal("own/secret-model-qx7.vrm", Form.Choices["character"].Value);
    }

    // No tone at all is taken; Save then falls back to the default tone, as it does for a draft
    // with every tone unticked by hand.
    [Fact]
    public void no_tone_at_all_is_taken_and_save_falls_back_to_the_default_tone()
    {
        var result = Form.Import(FileWith(("CalloutHandler/selected_tones", "[]")));

        Assert.True(result.Read);
        Assert.Empty(result.Problems);
        Assert.All(Form.Tones.Values, Assert.False);

        Assert.True(Form.Apply());

        Assert.Equal([CalloutHandler.DefaultTone], _app.Callouts!.SelectedTones);
    }

    // --- the log ---

    // Where the file was is where the user keeps things: the log says what happened, never where.
    [Fact]
    public void exporting_and_importing_are_logged_without_the_path()
    {
        var lines = new List<string>();
        AppLog.Sink = new ListSink(lines);
        var folder = Directory.CreateDirectory(Path.Combine(_tmp.FullName, "where-i-keep-things-qx7"));
        var path = Path.Combine(folder.FullName, "GoonerApp-settings.json");

        Form.ExportFile(path);
        var exported = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        exported["settings"]!.AsObject()["Look/note_track"] = "spiral";
        File.WriteAllText(path, exported.ToJsonString());
        Form.ImportFile(path);
        Form.ImportFile(Path.Combine(folder.FullName, "missing.json"));

        Assert.Contains(lines, line => line.Contains("Settings exported", StringComparison.Ordinal));
        Assert.Contains("Settings imported (1 problems)", lines);
        Assert.DoesNotContain(lines, line => line.Contains("where-i-keep-things-qx7", StringComparison.Ordinal));
    }

    private sealed class ListSink(List<string> lines) : ILogSink
    {
        public void Write(LogLevel level, string category, string message, object?[] args)
        {
            lock (lines) lines.Add(string.Format(CultureInfo.InvariantCulture, message, args));
        }
    }
}
