using System.Text.Json.Nodes;
using Gooner.Core.Data;
using Gooner.Core.Media;
using Gooner.Core.Migration;
using Gooner.Core.Panels;
using Gooner.Core.Randomness;
using Gooner.Core.Tests.Support;

namespace Gooner.Core.Tests.Panels;

// Port of tests/test_media_folder_picker_dialog.py: the folders a session plays from, and the
// preview grid of what is in them. What the Qt tests held about its nested event loops - the
// rebuild guard, the busy cursor, the frame-grab budget - has nothing to hold here: the engine
// grabs video stills in the background (VideoThumbnailer). The registry migration of the stored
// folders runs the startup import (ProfileMigration) where Python's dialog migrated on its first read.
public sealed class MediaFolderPickerTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("gooner-picker-");
    private readonly UserDataStore _store;

    public MediaFolderPickerTests() => _store = new UserDataStore(Path.Combine(_tmp.FullName, "appdata"));

    public void Dispose() => _tmp.Delete(recursive: true);

    private string Folder(string name, int count, string ext = "png")
    {
        var folder = Path.Combine(_tmp.FullName, name);
        Directory.CreateDirectory(folder);
        for (var i = 0; i < count; i++) File.WriteAllBytes(Path.Combine(folder, $"file{i}.{ext}"), [1]);
        return folder;
    }

    private MediaFolderPicker Picker(IReadOnlyList<string>? initial = null, Func<string, List<string>>? scan = null) =>
        new(_store, new SystemRandomSource(new Random(7)), initial, scan);

    [Fact]
    public void starts_with_no_folders_and_start_disabled()
    {
        var picker = Picker();

        Assert.Empty(picker.Folders);
        Assert.False(picker.CanStart);
    }

    [Fact]
    public void add_folder_appends_and_rescans()
    {
        var folder = Folder("a", 3);
        var picker = Picker();

        Assert.True(picker.Add(folder));

        Assert.Equal([folder], picker.Folders);
        Assert.Equal(3, picker.FilesByFolder[folder].Count);
        Assert.Equal([$"{folder}  (3 files)"], picker.Rows);
        Assert.True(picker.CanStart);
    }

    [Fact]
    public void add_duplicate_folder_is_noop()
    {
        var folder = Folder("a", 1);
        var picker = Picker();

        picker.Add(folder);
        Assert.False(picker.Add(folder));

        Assert.Equal([folder], picker.Folders);
    }

    [Fact]
    public void remove_selected_folder()
    {
        var a = Folder("a", 2);
        var b = Folder("b", 2);
        var picker = Picker([a, b]);

        picker.Remove(0);

        Assert.Equal([b], picker.Folders);
        Assert.DoesNotContain(a, picker.FilesByFolder.Keys);
    }

    [Fact]
    public void start_disabled_when_all_folders_empty() => Assert.False(Picker([Folder("empty", 0)]).CanStart);

    [Fact]
    public void start_enabled_when_any_folder_has_files() => Assert.True(Picker([Folder("empty", 0), Folder("b", 1)]).CanStart);

    [Fact]
    public void a_folder_that_is_gone_says_so()
    {
        var gone = Path.Combine(_tmp.FullName, "gone");

        var picker = Picker([gone]);

        Assert.Equal([$"{gone}  (folder not found)"], picker.Rows);
        Assert.False(picker.CanStart);
    }

    [Fact]
    public void on_start_sets_selected_files_as_union_of_all_folders() =>
        Assert.Equal(5, Picker([Folder("a", 2), Folder("b", 3)]).Start().Count);

    // Absolute paths into the user's collection: user data, kept where Privacy & Data can show and
    // delete them.
    [Fact]
    public void on_start_persists_folders_to_the_data_store()
    {
        var a = Folder("a", 1);

        Picker([a]).Start();

        Assert.Equal([a], ((JsonArray)_store.Load(MediaFolderPicker.StoreKey)!).Select(f => (string)f!));
    }

    [Fact]
    public void reopening_dialog_prefills_persisted_folders()
    {
        var a = Folder("a", 1);
        _store.Save(MediaFolderPicker.StoreKey, new JsonArray(a));

        Assert.Equal([a], Picker().Folders);
    }

    [Fact]
    public void persisted_folders_migrate_out_of_the_registry()
    {
        var a = Folder("a", 1);
        var registry = new FakeLegacySettings().Set("GoonerApp/last_selected_folders", new JsonArray(a).ToJsonString());

        ProfileMigration.Run(_store, registry, roamingDir: null);

        Assert.Equal([a], Picker().Folders);
        Assert.Equal([a], ((JsonArray)_store.Load(MediaFolderPicker.StoreKey)!).Select(f => (string)f!));
        Assert.False(registry.Contains("GoonerApp/last_selected_folders"));
    }

    [Fact]
    public void stored_folders_that_are_not_a_list_are_ignored()
    {
        _store.Save(MediaFolderPicker.StoreKey, new JsonObject { ["a"] = 1 });

        Assert.Empty(Picker().Folders);
    }

    [Fact]
    public void cancel_does_not_persist_folders()
    {
        _ = Picker([Folder("a", 1)]);

        Assert.Null(_store.Load(MediaFolderPicker.StoreKey));
    }

    // --- the preview grid ---

    [Fact]
    public void thumbnail_grid_count_matches_computed_grid_size()
    {
        var picker = Picker([Folder("a", 200)]);

        picker.Resample(24);

        Assert.Equal(24, picker.Thumbnails.Count);
    }

    [Fact]
    public void a_small_collection_fills_what_it_can()
    {
        var picker = Picker([Folder("a", 10)]);

        picker.Resample(24);

        Assert.Equal(10, picker.Thumbnails.Count);
    }

    [Fact]
    public void adjust_thumbnail_count_grows_without_touching_existing_cells()
    {
        var picker = Picker([Folder("a", 200)]);
        picker.Resample(10);
        var original = picker.Thumbnails.ToList();

        picker.Adjust(15);

        Assert.Equal(15, picker.Thumbnails.Count);
        Assert.Equal(original, picker.Thumbnails.Take(10));
        Assert.Equal(15, picker.Thumbnails.Distinct().Count());
    }

    [Fact]
    public void adjust_thumbnail_count_shrinks_by_dropping_from_the_end()
    {
        var picker = Picker([Folder("a", 200)]);
        picker.Resample(15);
        var kept = picker.Thumbnails.Take(10).ToList();

        picker.Adjust(10);

        Assert.Equal(kept, picker.Thumbnails);
    }

    // Adding or removing a folder resamples everything, so the grid shows what is in the new set.
    [Fact]
    public void rescan_always_fully_replaces_thumbnails_even_if_count_unchanged()
    {
        var picker = Picker([Folder("a", 200)]);
        picker.Resample(24);
        var generation = picker.Generation;

        picker.Rescan();

        Assert.True(picker.Generation > generation);
        Assert.Equal(24, picker.Thumbnails.Count);
    }

    [Fact]
    public void a_resize_does_not_count_as_a_new_sample()
    {
        var picker = Picker([Folder("a", 200)]);
        picker.Resample(10);
        var generation = picker.Generation;

        picker.Adjust(15);

        Assert.Equal(generation, picker.Generation);
    }

    [Fact]
    public void video_cap_enforced_on_initial_refresh()
    {
        var picker = Picker([Folder("videos", 50, "mp4"), Folder("images", 50)]);

        picker.Resample(30);

        Assert.True(picker.Thumbnails.Count(IsVideo) <= MediaFolderPicker.MaxVideoThumbnails);
    }

    [Fact]
    public void video_cap_enforced_after_growing_via_resize()
    {
        var picker = Picker([Folder("videos", 50, "mp4"), Folder("images", 50)]);
        picker.Resample(10);

        picker.Adjust(40);

        Assert.True(picker.Thumbnails.Count(IsVideo) <= MediaFolderPicker.MaxVideoThumbnails);
    }

    private static bool IsVideo(string path) => MediaKinds.Of(path) == MediaKind.Video;

    // --- per-folder scan caching ---

    [Fact]
    public void adding_a_folder_does_not_rewalk_previously_scanned_folders()
    {
        var a = Folder("a", 3);
        var b = Folder("b", 2);
        var walked = new List<string>();
        var picker = Picker([a], folder =>
        {
            walked.Add(folder);
            return MediaKinds.FindSupportedFiles(folder);
        });
        walked.Clear();

        picker.Add(b);

        Assert.Equal([b], walked);
        Assert.Equal(3, picker.FilesByFolder[a].Count);
        Assert.Equal(2, picker.FilesByFolder[b].Count);
    }

    [Fact]
    public void removing_a_folder_does_not_rescan_remaining_folders()
    {
        var a = Folder("a", 3);
        var b = Folder("b", 2);
        var walked = new List<string>();
        var picker = Picker([a, b], folder =>
        {
            walked.Add(folder);
            return MediaKinds.FindSupportedFiles(folder);
        });
        walked.Clear();

        picker.Remove(0);

        Assert.Empty(walked);
        Assert.Equal(2, picker.FilesByFolder[b].Count);
    }

    [Fact]
    public void rescan_invalidates_cache_for_a_folder_that_disappeared()
    {
        var a = Folder("a", 3);
        var picker = Picker([a]);
        Assert.Equal(3, picker.FilesByFolder[a].Count);

        Directory.Delete(a, recursive: true);
        picker.Rescan();

        Assert.Empty(picker.FilesByFolder[a]);
    }

    // --- folders dropped onto the picker (Godot's FilesDropped) ---

    private static List<string> Walked(out Func<string, List<string>> scan)
    {
        var walked = new List<string>();
        scan = folder =>
        {
            walked.Add(folder);
            return MediaKinds.FindSupportedFiles(folder);
        };
        return walked;
    }

    // The same folder written another way: Godot's own dialog gives forward slashes, Explorer
    // backslashes; a trailing separator or dot segments name the same folder too.
    private static string Spelled(string folder, string how) => how switch
    {
        "forward slashes" => folder.Replace('\\', '/'),
        "trailing separator" => folder + Path.DirectorySeparatorChar,
        "forward slashes and a trailing one" => folder.Replace('\\', '/') + "/",
        "dot segments" => Path.Combine(folder, "..", Path.GetFileName(folder), "."),
        _ => throw new ArgumentOutOfRangeException(nameof(how), how, null),
    };

    [Fact]
    public void dropping_a_folder_adds_it()
    {
        var a = Folder("a", 3);
        var picker = Picker([]);

        Assert.Equal(1, picker.AddDropped([a]));

        Assert.Equal([a], picker.Folders);
        Assert.Equal(3, picker.FilesByFolder[a].Count);
        Assert.True(picker.CanStart);
    }

    // Any file, not only media: the folder it is in may well hold media.
    [Fact]
    public void dropping_a_file_adds_the_folder_it_is_in()
    {
        var a = Folder("a", 2);
        var note = Path.Combine(a, "readme.txt");
        File.WriteAllText(note, "not media");
        var picker = Picker([]);

        Assert.Equal(1, picker.AddDropped([note]));

        Assert.Equal([a], picker.Folders);
        Assert.Equal(2, picker.FilesByFolder[a].Count);
    }

    [Fact]
    public void dropping_a_media_file_adds_the_folder_it_is_in()
    {
        var a = Folder("a", 2);
        var picker = Picker([]);

        Assert.Equal(1, picker.AddDropped([Path.Combine(a, "file0.png")]));

        Assert.Equal([a], picker.Folders);
    }

    [Fact]
    public void dropped_paths_that_name_nothing_are_skipped()
    {
        var a = Folder("a", 1);
        var gone = Path.Combine(_tmp.FullName, "gone");
        var goneFile = Path.Combine(a, "gone.png");
        var picker = Picker([]);

        Assert.Equal(1, picker.AddDropped([null!, "", "   ", gone, goneFile, a]));

        Assert.Equal([a], picker.Folders);
    }

    [Fact]
    public void a_drop_with_nothing_usable_adds_nothing_and_leaves_the_grid_alone()
    {
        var a = Folder("a", 20);
        var walked = Walked(out var scan);
        var picker = Picker([a], scan);
        picker.Resample(10);
        var generation = picker.Generation;
        var shown = picker.Thumbnails.ToList();
        walked.Clear();

        Assert.Equal(0, picker.AddDropped([null!, "", Path.Combine(_tmp.FullName, "gone")]));

        Assert.Equal([a], picker.Folders);
        Assert.Empty(walked);
        Assert.Equal(generation, picker.Generation);
        Assert.Equal(shown, picker.Thumbnails);
    }

    [Fact]
    public void an_empty_drop_adds_nothing() => Assert.Equal(0, Picker([]).AddDropped([]));

    [Fact]
    public void dropping_a_folder_already_listed_adds_nothing()
    {
        var a = Folder("a", 1);
        var picker = Picker([a]);

        Assert.Equal(0, picker.AddDropped([a]));

        Assert.Equal([a], picker.Folders);
    }

    [Fact]
    public void dropping_a_file_of_a_folder_already_listed_adds_nothing()
    {
        var a = Folder("a", 2);
        var picker = Picker([a]);

        Assert.Equal(0, picker.AddDropped([Path.Combine(a, "file1.png")]));

        Assert.Equal([a], picker.Folders);
    }

    [Theory]
    [InlineData("forward slashes")]
    [InlineData("trailing separator")]
    [InlineData("forward slashes and a trailing one")]
    [InlineData("dot segments")]
    public void a_listed_folder_dropped_spelled_differently_is_not_added_again(string how)
    {
        var a = Folder("a", 1);
        var picker = Picker([a]);

        Assert.Equal(0, picker.AddDropped([Spelled(a, how)]));

        Assert.Equal([a], picker.Folders);
    }

    // The other way round: the list holds a spelling (stored from Godot's dialog, say) and the drop
    // gives the plain one.
    [Theory]
    [InlineData("forward slashes")]
    [InlineData("trailing separator")]
    [InlineData("forward slashes and a trailing one")]
    [InlineData("dot segments")]
    public void a_folder_listed_spelled_differently_is_not_added_again_by_a_drop(string how)
    {
        var a = Folder("a", 1);
        var listed = Spelled(a, how);
        var picker = Picker([listed]);

        Assert.Equal(0, picker.AddDropped([a, Path.Combine(a, "file0.png")]));

        Assert.Equal([listed], picker.Folders);
    }

    [Fact]
    public void a_relative_path_to_a_listed_folder_is_not_added_again()
    {
        var a = Folder("a", 1);
        var picker = Picker([a]);
        var previous = Environment.CurrentDirectory;
        Environment.CurrentDirectory = _tmp.FullName;
        try
        {
            Assert.Equal(0, picker.AddDropped(["a", Path.Combine(".", "a", "file0.png")]));
            Assert.False(picker.Add("a"));
        }
        finally
        {
            Environment.CurrentDirectory = previous;
        }

        Assert.Equal([a], picker.Folders);
    }

    // Windows' file system ignores letter case, so C:\Media and c:\media are one folder.
    [WindowsFact]
    public void a_listed_folder_dropped_in_another_letter_case_is_not_added_again()
    {
        var a = Folder("a", 1);
        var picker = Picker([a]);

        Assert.Equal(0, picker.AddDropped([a.ToUpperInvariant(), Path.Combine(a.ToUpperInvariant(), "FILE0.PNG")]));
        Assert.False(picker.Add(a.ToUpperInvariant()));

        Assert.Equal([a], picker.Folders);
    }

    [WindowsFact]
    public void one_folder_dropped_in_two_letter_cases_is_added_once()
    {
        var a = Folder("a", 1);
        var picker = Picker([]);

        Assert.Equal(1, picker.AddDropped([a, a.ToUpperInvariant()]));

        Assert.Single(picker.Folders);
    }

    [Fact]
    public void two_files_from_one_folder_add_it_once()
    {
        var a = Folder("a", 2);
        var walked = Walked(out var scan);
        var picker = Picker([], scan);

        Assert.Equal(1, picker.AddDropped([Path.Combine(a, "file0.png"), Path.Combine(a, "file1.png")]));

        Assert.Equal([a], picker.Folders);
        Assert.Single(walked);
    }

    [Theory]
    [InlineData("forward slashes")]
    [InlineData("trailing separator")]
    [InlineData("dot segments")]
    public void one_folder_dropped_as_itself_a_file_in_it_and_another_spelling_is_added_once(string how)
    {
        var a = Folder("a", 2);
        var walked = Walked(out var scan);
        var picker = Picker([], scan);

        Assert.Equal(1, picker.AddDropped([a, Path.Combine(a, "file0.png"), Spelled(a, how)]));

        Assert.Equal([a], picker.Folders);
        Assert.Single(walked);
    }

    // --- Add (the "Add Folder..." dialog) follows the same rule ---

    [Theory]
    [InlineData("forward slashes")]
    [InlineData("trailing separator")]
    [InlineData("forward slashes and a trailing one")]
    [InlineData("dot segments")]
    public void add_does_not_add_a_listed_folder_spelled_differently(string how)
    {
        var a = Folder("a", 1);
        var picker = Picker([]);
        picker.Add(a);

        Assert.False(picker.Add(Spelled(a, how)));

        Assert.Equal([a], picker.Folders);
    }

    // Godot's dialog gives forward slashes; a folder it added is not added again in Explorer's
    // spelling.
    [Theory]
    [InlineData("forward slashes")]
    [InlineData("trailing separator")]
    [InlineData("forward slashes and a trailing one")]
    [InlineData("dot segments")]
    public void add_does_not_add_the_plain_spelling_of_a_folder_listed_another_way(string how)
    {
        var a = Folder("a", 1);
        var picker = Picker([]);
        picker.Add(Spelled(a, how));

        Assert.False(picker.Add(a));

        Assert.Equal([a], picker.Folders);
    }

    // The dialog's folder goes in as a full path, as a drop's does: the list never shows two styles.
    [Theory]
    [InlineData("forward slashes")]
    [InlineData("trailing separator")]
    [InlineData("forward slashes and a trailing one")]
    [InlineData("dot segments")]
    public void add_stores_the_full_path(string how)
    {
        var a = Folder("a", 2);
        var picker = Picker([]);

        Assert.True(picker.Add(Spelled(a, how)));

        Assert.Equal([a], picker.Folders);
        Assert.Equal(2, picker.FilesByFolder[a].Count);
    }

    // What cannot be made a full path is kept as given, as before - and shown as not found.
    [Fact]
    public void add_keeps_a_path_that_cannot_be_made_full_as_given()
    {
        const string odd = "no\0such\0folder";
        var picker = Picker([]);

        Assert.True(picker.Add(odd));

        Assert.Equal([odd], picker.Folders);
        Assert.False(picker.CanStart);
    }

    [Fact]
    public void add_does_not_add_a_folder_a_drop_added()
    {
        var a = Folder("a", 1);
        var picker = Picker([]);
        picker.AddDropped([Path.Combine(a, "file0.png")]);

        Assert.False(picker.Add(a.Replace('\\', '/')));

        Assert.Equal([a], picker.Folders);
    }

    [Fact]
    public void a_drop_does_not_add_a_folder_the_dialog_added()
    {
        var a = Folder("a", 1);
        var picker = Picker([]);
        picker.Add(a.Replace('\\', '/'));

        Assert.Equal(0, picker.AddDropped([a, Path.Combine(a, "file0.png")]));

        Assert.Equal([a], picker.Folders);
    }

    [Fact]
    public void add_of_an_empty_path_is_still_refused()
    {
        var picker = Picker([]);

        Assert.False(picker.Add(""));

        Assert.Empty(picker.Folders);
    }

    // --- what a drop counts, walks and resamples ---

    [Fact]
    public void a_drop_returns_how_many_folders_were_newly_added()
    {
        var a = Folder("a", 1);
        var b = Folder("b", 1);
        var c = Folder("c", 1);
        var picker = Picker([a]);

        var added = picker.AddDropped([a, b, Path.Combine(c, "file0.png"), Path.Combine(b, "file0.png"),
            Path.Combine(_tmp.FullName, "gone")]);

        Assert.Equal(2, added);
        Assert.Equal([a, b, c], picker.Folders);
    }

    [Fact]
    public void a_drop_walks_each_new_folder_once_and_never_a_listed_one()
    {
        var a = Folder("a", 3);
        var b = Folder("b", 2);
        var c = Folder("c", 4);
        var walked = Walked(out var scan);
        var picker = Picker([a], scan);
        walked.Clear();

        picker.AddDropped([a, Path.Combine(a, "file0.png"), b, Path.Combine(c, "file1.png"), Path.Combine(b, "file1.png"), c]);

        Assert.Equal([b, c], walked);
        Assert.Equal(3, picker.FilesByFolder[a].Count);
        Assert.Equal(2, picker.FilesByFolder[b].Count);
        Assert.Equal(4, picker.FilesByFolder[c].Count);
    }

    [Fact]
    public void a_drop_of_several_folders_resamples_the_grid_once_from_all_of_them()
    {
        var b = Folder("b", 5);
        var c = Folder("c", 5);
        var picker = Picker([]);
        picker.Resample(10);
        var generation = picker.Generation;

        picker.AddDropped([b, c]);

        Assert.Equal(generation + 1, picker.Generation);
        Assert.Equal(10, picker.Thumbnails.Count);
        Assert.Equal(10, picker.Thumbnails.Distinct().Count());
    }

    [Fact]
    public void dropped_folders_go_to_the_end_in_the_order_dropped()
    {
        var a = Folder("a", 1);
        var b = Folder("b", 1);
        var c = Folder("c", 1);
        var d = Folder("d", 1);
        var picker = Picker([a]);

        picker.AddDropped([c, Path.Combine(b, "file0.png"), Path.Combine(c, "file0.png"), d]);

        Assert.Equal([a, c, b, d], picker.Folders);
    }

    // Folders are remembered on Start only, as before.
    [Fact]
    public void a_drop_remembers_nothing()
    {
        var a = Folder("a", 1);

        Picker([]).AddDropped([a]);

        Assert.Null(_store.Load(MediaFolderPicker.StoreKey));
    }

    [Fact]
    public void a_drop_leaves_the_remembered_folders_as_they_were()
    {
        var a = Folder("a", 1);
        var b = Folder("b", 1);
        _store.Save(MediaFolderPicker.StoreKey, new JsonArray(a));
        var picker = Picker();

        picker.AddDropped([b]);

        Assert.Equal([a], ((JsonArray)_store.Load(MediaFolderPicker.StoreKey)!).Select(f => (string)f!));
    }
    // --- dropped folders are stored as full paths ---

    [Theory]
    [InlineData("forward slashes and a trailing one")]
    [InlineData("dot segments")]
    public void a_dropped_folder_is_stored_as_its_full_path(string how)
    {
        var a = Folder("a", 3);
        var picker = Picker([]);

        Assert.Equal(1, picker.AddDropped([Spelled(a, how)]));

        Assert.Equal([a], picker.Folders);
        Assert.Equal(3, picker.FilesByFolder[a].Count);
    }

    // Only folders already listed, every one usable: nothing is walked and the grid stays as it was.
    [Fact]
    public void a_drop_of_listed_folders_only_leaves_the_grid_alone()
    {
        var a = Folder("a", 20);
        var b = Folder("b", 20);
        var walked = Walked(out var scan);
        var picker = Picker([a, b], scan);
        picker.Resample(10);
        var generation = picker.Generation;
        var shown = picker.Thumbnails.ToList();
        walked.Clear();

        Assert.Equal(0, picker.AddDropped([a, Path.Combine(b, "file3.png"), Spelled(a, "forward slashes")]));

        Assert.Empty(walked);
        Assert.Equal(generation, picker.Generation);
        Assert.Equal(shown, picker.Thumbnails);
    }

    // --- overlapping folders play every file once ---

    private static int DistinctFiles(IEnumerable<string> files) =>
        files.Select(Path.GetFullPath).Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).Count();

    [Fact]
    public void start_plays_a_file_once_when_a_subfolder_is_dropped_onto_its_listed_parent()
    {
        var a = Folder("a", 2);
        var sub = Folder(Path.Combine("a", "sub"), 3);
        var picker = Picker([a]);
        picker.AddDropped([sub]);
        Assert.Equal([a, sub], picker.Folders);

        var files = picker.Start();

        Assert.Equal(5, files.Count);
        Assert.Equal(5, DistinctFiles(files));
    }

    [Fact]
    public void start_plays_a_file_once_when_a_parent_is_dropped_onto_its_listed_subfolder()
    {
        var a = Folder("a", 2);
        var sub = Folder(Path.Combine("a", "sub"), 3);
        var picker = Picker([sub]);
        picker.AddDropped([a]);
        Assert.Equal([sub, a], picker.Folders);

        var files = picker.Start();

        Assert.Equal(5, files.Count);
        Assert.Equal(5, DistinctFiles(files));
    }

    // A list stored before spellings were told apart may name one folder twice.
    [Fact]
    public void start_plays_a_file_once_when_the_stored_list_names_one_folder_two_ways()
    {
        var a = Folder("a", 2);
        _store.Save(MediaFolderPicker.StoreKey, new JsonArray(a, Spelled(a, "forward slashes and a trailing one")));

        var files = Picker().Start();

        Assert.Equal(2, files.Count);
        Assert.Equal(2, DistinctFiles(files));
    }

    [WindowsFact]
    public void start_plays_a_file_once_when_the_stored_list_names_one_folder_in_two_letter_cases()
    {
        var a = Folder("a", 2);
        _store.Save(MediaFolderPicker.StoreKey, new JsonArray(a, a.ToUpperInvariant()));

        var files = Picker().Start();

        Assert.Equal(2, files.Count);
        Assert.Equal(2, DistinctFiles(files));
    }
}
