using Goo.Widgets;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace Halawa.Tests;

public class BookmarkTests
{
    [Test]
    public async Task RemovingFromBarPreservesBookmarkAcrossRestart()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var profile = new BonBonProfile(folder.FullName);
            var bookmark = new BookmarkNode { Title = "Scripting News", Url = "https://example.test/" };
            var second = new BookmarkNode { Title = "Other", Url = "https://example.test/other" };
            profile.UpdateBookmarks(nodes => { nodes[0].Children.AddRange([bookmark, second]); return true; });
            await Assert.That(BookmarkOutline.IsBookmarkOnBar(profile.Bookmarks(), bookmark.Id)).IsTrue();
            await Assert.That(profile.UpdateBookmarks(nodes => BookmarkOutline.RemoveBookmarkFromBar(nodes, bookmark.Id))).IsTrue();
            var saved = new BonBonProfile(folder.FullName).Bookmarks();
            await Assert.That(BookmarkOutline.IsBookmarkOnBar(saved, bookmark.Id)).IsFalse();
            await Assert.That(saved[0].Children.Count).IsEqualTo(1);
            await Assert.That(saved[0].Children[0].Id).IsEqualTo(second.Id);
            await Assert.That(saved[1].Id).IsEqualTo(bookmark.Id);
            await Assert.That(saved[1].Title).IsEqualTo(bookmark.Title);
            await Assert.That(saved[1].Url).IsEqualTo(bookmark.Url);
            await Assert.That(BookmarkOutline.RemoveBookmarkFromBar(saved, bookmark.Id)).IsFalse();
        }
        finally { folder.Delete(recursive: true); }
    }

    [Test]
    public async Task LegacyBookmarksMigrateOnFirstEditWithoutLosingSettings()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "config.json"), """
                {"stylesheet":"book","bookmarks":{"https://example.test/":"Example"},"customOption":{"x":1}}
                """);
            var profile = new BonBonProfile(folder.FullName);
            var first = profile.Bookmarks();
            await Assert.That(first.Count).IsEqualTo(2);
            await Assert.That(first[0].Id).IsEqualTo(BookmarkOutline.BarId);
            await Assert.That(first[1].Title).IsEqualTo("Example");
            var legacyId = first[1].Id;
            profile.UpdateBookmarks(nodes =>
            {
                var legacy = BookmarkOutline.Find(nodes, legacyId);
                if (legacy is null) return false;
                legacy.Title = "Renamed";
                nodes[0].Children.Add(new BookmarkNode { Title = "Other", Url = "https://other.test/" });
                return true;
            });
            var reopened = new BonBonProfile(folder.FullName);
            var saved = reopened.Bookmarks();
            await Assert.That(saved[0].Children[0].Url).IsEqualTo("https://other.test/");
            await Assert.That(saved[1].Url).IsEqualTo("https://example.test/");
            await Assert.That(saved[1].Title).IsEqualTo("Renamed");
            await Assert.That(reopened.Settings().Stylesheet).IsEqualTo("book");
            await Assert.That(File.ReadAllText(Path.Combine(folder.FullName, "config.json"))).Contains("customOption");
        }
        finally { folder.Delete(recursive: true); }
    }

    [Test]
    public async Task ReorderingPreservesHierarchyAndRejectsCycles()
    {
        var bar = BookmarkOutline.Bar();
        var folder = new BookmarkNode { Title = "Folder" };
        var nested = new BookmarkNode { Title = "Nested" };
        var first = new BookmarkNode { Title = "First", Url = "https://example.test/1" };
        var second = new BookmarkNode { Title = "Second", Url = "https://example.test/2" };
        folder.Children.Add(nested);
        var nodes = new List<BookmarkNode> { bar, folder, first, second };
        await Assert.That(BookmarkOutline.Move(nodes, first.Id, bar.Id, TreeDropPosition.Into)).IsTrue();
        await Assert.That(bar.Children[0].Id).IsEqualTo(first.Id);
        await Assert.That(BookmarkOutline.Move(nodes, folder.Id, nested.Id, TreeDropPosition.Into)).IsFalse();
        await Assert.That(BookmarkOutline.Move(nodes, BookmarkOutline.BarId, folder.Id, TreeDropPosition.Into)).IsFalse();
        await Assert.That(BookmarkOutline.Move(nodes, second.Id, folder.Id, TreeDropPosition.Before)).IsTrue();
        await Assert.That(nodes[1].Id).IsEqualTo(second.Id);
        await Assert.That(folder.Children[0].Id).IsEqualTo(nested.Id);
    }

    [Test]
    public async Task SavingExistingBookmarkUpdatesItsTitleWithinFolder()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var profile = new BonBonProfile(folder.FullName);
            profile.UpdateBookmarks(nodes => { nodes[0].Children.Add(new BookmarkNode { Title = "Old", Url = "https://example.test/" }); return true; });
            profile.SaveBookmark("https://example.test/", "Updated");
            var saved = profile.Bookmarks();
            await Assert.That(saved.Count).IsEqualTo(1);
            await Assert.That(saved[0].Children.Count).IsEqualTo(1);
            await Assert.That(saved[0].Children[0].Title).IsEqualTo("Updated");
        }
        finally { folder.Delete(recursive: true); }
    }
}
