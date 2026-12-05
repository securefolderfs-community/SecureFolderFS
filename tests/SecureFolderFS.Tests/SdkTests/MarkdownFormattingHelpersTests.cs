using NUnit.Framework;
using SecureFolderFS.Sdk.Helpers;

namespace SecureFolderFS.Tests.SdkTests
{
    [TestFixture]
    public class MarkdownFormattingHelpersTests
    {
        [Test]
        public void ToggleInline_ShouldWrapSelection()
        {
            var edit = MarkdownFormattingHelpers.ToggleInline("say hello", 4, 5, "**");

            Assert.That(edit, Is.EqualTo(new TextEdit("say **hello**", 6, 5)));
        }

        [Test]
        public void ToggleInline_ShouldUnwrapMarkersAroundSelection()
        {
            var edit = MarkdownFormattingHelpers.ToggleInline("say **hello**", 6, 5, "**");

            Assert.That(edit, Is.EqualTo(new TextEdit("say hello", 4, 5)));
        }

        [Test]
        public void ToggleInline_ShouldUnwrapMarkersInsideSelection()
        {
            var edit = MarkdownFormattingHelpers.ToggleInline("say **hello**", 4, 9, "**");

            Assert.That(edit, Is.EqualTo(new TextEdit("say hello", 4, 5)));
        }

        [Test]
        public void ToggleInline_WithoutSelection_ShouldPlaceCaretBetweenMarkers()
        {
            var edit = MarkdownFormattingHelpers.ToggleInline("ab", 1, 0, "_");

            Assert.That(edit, Is.EqualTo(new TextEdit("a__b", 2, 0)));
        }

        [Test]
        public void ToggleLinePrefix_ShouldPrefixEveryTouchedLine()
        {
            var edit = MarkdownFormattingHelpers.ToggleLinePrefix("one\ntwo\nthree", 1, 5, "- ", MarkdownFormattingHelpers.ListPrefixes);

            Assert.That(edit.Text, Is.EqualTo("- one\n- two\nthree"));
            Assert.That(edit.SelectionStart, Is.EqualTo(0));
            Assert.That(edit.SelectionLength, Is.EqualTo("- one\n- two".Length));
        }

        [Test]
        public void ToggleLinePrefix_ShouldRemovePrefixWhenAllLinesHaveIt()
        {
            var edit = MarkdownFormattingHelpers.ToggleLinePrefix("> a\n> b", 0, 7, "> ", MarkdownFormattingHelpers.QuotePrefixes);

            Assert.That(edit.Text, Is.EqualTo("a\nb"));
        }

        [Test]
        public void ToggleLinePrefix_ShouldReplaceOtherHeadingLevel()
        {
            var edit = MarkdownFormattingHelpers.ToggleLinePrefix("## Title", 5, 0, "# ", MarkdownFormattingHelpers.HeadingPrefixes);

            Assert.That(edit.Text, Is.EqualTo("# Title"));
            Assert.That(edit.SelectionStart, Is.EqualTo(4));
        }

        [Test]
        public void ToggleLinePrefix_OnEmptyLine_ShouldPlaceCaretAfterPrefix()
        {
            var edit = MarkdownFormattingHelpers.ToggleLinePrefix("a\n", 2, 0, "- ", MarkdownFormattingHelpers.ListPrefixes);

            Assert.That(edit, Is.EqualTo(new TextEdit("a\n- ", 4, 0)));
        }

        [Test]
        public void ContinueList_ShouldRepeatBullet()
        {
            var edit = MarkdownFormattingHelpers.ContinueList("- milk", 6);

            Assert.That(edit, Is.EqualTo(new TextEdit("- milk\n- ", 9, 0)));
        }

        [Test]
        public void ContinueList_ShouldIncrementNumber()
        {
            var edit = MarkdownFormattingHelpers.ContinueList("  9. nine", 9);

            Assert.That(edit?.Text, Is.EqualTo("  9. nine\n  10. "));
        }

        [Test]
        public void ContinueList_ShouldStartNextTaskUnticked()
        {
            var edit = MarkdownFormattingHelpers.ContinueList("- [x] done", 10);

            Assert.That(edit?.Text, Is.EqualTo("- [x] done\n- [ ] "));
        }

        [Test]
        public void ContinueList_OnEmptyItem_ShouldEndList()
        {
            var edit = MarkdownFormattingHelpers.ContinueList("- a\n- ", 6);

            Assert.That(edit, Is.EqualTo(new TextEdit("- a\n", 4, 0)));
        }

        [Test]
        public void ContinueList_OutsideList_ShouldReturnNull()
        {
            Assert.That(MarkdownFormattingHelpers.ContinueList("plain", 5), Is.Null);
        }

        [Test]
        public void InsertLink_ShouldSelectPlaceholderAddress()
        {
            var edit = MarkdownFormattingHelpers.InsertLink("see docs", 4, 4);

            Assert.That(edit.Text, Is.EqualTo("see [docs](https://)"));
            Assert.That(edit.Text.Substring(edit.SelectionStart, edit.SelectionLength), Is.EqualTo("https://"));
        }

        [Test]
        public void InsertLink_WithSelectedAddress_ShouldUseItAsTarget()
        {
            var edit = MarkdownFormattingHelpers.InsertLink("https://a.b", 0, 11);

            Assert.That(edit, Is.EqualTo(new TextEdit("[](https://a.b)", 1, 0)));
        }

        [Test]
        public void ToggleCode_AcrossLines_ShouldFenceAndUnfence()
        {
            var fenced = MarkdownFormattingHelpers.ToggleCode("a\nb", 0, 3);
            Assert.That(fenced.Text, Is.EqualTo("```\na\nb\n```"));

            var unfenced = MarkdownFormattingHelpers.ToggleCode(fenced.Text, 0, fenced.Text.Length);
            Assert.That(unfenced.Text, Is.EqualTo("a\nb"));
        }

        [Test]
        public void InsertDivider_ShouldSeparateFromText()
        {
            var edit = MarkdownFormattingHelpers.InsertDivider("text", 4, 0);

            // Directly under a line of text, '---' would turn that line into a heading
            Assert.That(edit.Text, Is.EqualTo("text\n\n---\n\n"));
        }

        [Test]
        public void InsertImage_ShouldGetOwnParagraph()
        {
            var edit = MarkdownFormattingHelpers.InsertImage("before after", 7, 0, "Sunset", "Attachments/sunset.png");

            Assert.That(edit.Text, Is.EqualTo("before \n\n![Sunset](Attachments/sunset.png)\n\nafter"));
            Assert.That(edit.SelectionStart, Is.EqualTo(edit.Text.IndexOf("after", StringComparison.Ordinal)));
        }

        [Test]
        public void InsertImage_WithSpacesInAddress_ShouldUseAngleBrackets()
        {
            var edit = MarkdownFormattingHelpers.InsertImage(string.Empty, 0, 0, "A [b]", "Attachments/photo (1).png");

            Assert.That(edit.Text, Is.EqualTo("![A b](<Attachments/photo (1).png>)\n\n"));
        }
    }
}
