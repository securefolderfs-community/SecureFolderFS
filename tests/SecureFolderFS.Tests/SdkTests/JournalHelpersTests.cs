using NUnit.Framework;
using SecureFolderFS.Sdk.Helpers;

namespace SecureFolderFS.Tests.SdkTests
{
    [TestFixture]
    public class JournalHelpersTests
    {
        [Test]
        public void ComposeThenSplit_ShouldRoundTrip()
        {
            var document = JournalHelpers.Compose("Morning pages", "A quiet start.\n\n- coffee");
            var (title, body) = JournalHelpers.Split(document);

            Assert.That(document, Does.StartWith("# Morning pages\n\n"));
            Assert.That(title, Is.EqualTo("Morning pages"));
            Assert.That(body, Is.EqualTo("A quiet start.\n\n- coffee"));
        }

        [Test]
        public void Split_WithoutHeading_ShouldKeepEverythingInBody()
        {
            var (title, body) = JournalHelpers.Split("Just a note\nsecond line");

            Assert.That(title, Is.Empty);
            Assert.That(body, Is.EqualTo("Just a note\nsecond line"));
        }

        [Test]
        public void Split_WithSecondLevelHeading_ShouldNotTreatItAsTitle()
        {
            var (title, _) = JournalHelpers.Split("## Section\ntext");

            Assert.That(title, Is.Empty);
        }

        [Test]
        public void Compose_WithoutTitle_ShouldNotAddHeading()
        {
            Assert.That(JournalHelpers.Compose("  ", "Body"), Is.EqualTo("Body"));
        }

        [TestCase("Weekend: plans/ideas?", "2026-09-23 Weekend plansideas.md")]
        [TestCase("   ", "2026-09-23.md")]
        [TestCase("???", "2026-09-23.md")]
        [TestCase("Ends with dots...", "2026-09-23 Ends with dots.md")]
        public void GetFileName_ShouldSanitizeTitle(string title, string expected)
        {
            var name = JournalHelpers.GetFileName(new DateTime(2026, 9, 23), title, ".md", 60);

            Assert.That(name, Is.EqualTo(expected));
        }

        [Test]
        public void GetFileName_ShouldTruncateLongTitles()
        {
            var name = JournalHelpers.GetFileName("2026-09-23", new string('a', 100), ".md", 10);

            Assert.That(name, Is.EqualTo("2026-09-23 aaaaaaaaaa.md"));
        }

        [TestCase("2026-09-23 Title.md", "2026-09-23")]
        [TestCase("2026-09-23.md", "2026-09-23")]
        [TestCase("My notes.md", null)]
        [TestCase("2026-09-231.md", null)]
        public void GetDatePrefix_ShouldOnlyMatchJournalNames(string fileName, string? expected)
        {
            Assert.That(JournalHelpers.GetDatePrefix(fileName), Is.EqualTo(expected));
        }

        [Test]
        public void GetTitleFromFileName_ShouldDropDatePrefix()
        {
            Assert.That(JournalHelpers.GetTitleFromFileName("2026-09-23 Trip.md"), Is.EqualTo("Trip"));
            Assert.That(JournalHelpers.GetTitleFromFileName("2026-09-23.md"), Is.Empty);
            Assert.That(JournalHelpers.GetTitleFromFileName("Groceries.txt"), Is.EqualTo("Groceries"));
        }

        [Test]
        public void GetSnippet_ShouldStripMarkdown()
        {
            var body = "## Today\n\n> **Rain** on the _window_\n- [x] Read [a book](https://example.com)\n```\ncode()\n```\n---\n`done`";
            var snippet = JournalHelpers.GetSnippet(body, 200);

            Assert.That(snippet, Is.EqualTo("Today Rain on the window Read a book done"));
        }

        [Test]
        public void GetSnippet_ShouldTruncateWithEllipsis()
        {
            var snippet = JournalHelpers.GetSnippet(new string('a', 50), 10);

            Assert.That(snippet, Is.EqualTo("aaaaaaaaaa…"));
        }

        [Test]
        public void CountWords_ShouldIgnoreMarkdownSymbols()
        {
            Assert.That(JournalHelpers.CountWords("# Title\n\n- one two\n---\n"), Is.EqualTo(3));
        }

        [Test]
        public void GetSnippet_ShouldLeaveOutImages()
        {
            var snippet = JournalHelpers.GetSnippet("![Photo (1)](<Attachments/photo (1).png>)\n\nHello World!", 140);

            Assert.That(snippet, Is.EqualTo("Hello World!"));
        }

        [Test]
        public void CountWords_ShouldNotCountImages()
        {
            Assert.That(JournalHelpers.CountWords("![A long description](<Attachments/a b c.png>)\n\nHello World!"), Is.EqualTo(2));
        }
    }
}
