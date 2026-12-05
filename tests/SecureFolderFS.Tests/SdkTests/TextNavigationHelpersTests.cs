using NUnit.Framework;
using SecureFolderFS.Sdk.Helpers;

namespace SecureFolderFS.Tests.SdkTests
{
    [TestFixture]
    public class TextNavigationHelpersTests
    {
        private const string TEXT = "one two\rthree\r\rfour";

        [TestCase(5, 0)]   // Inside the first paragraph
        [TestCase(10, 8)]  // Inside "three"
        [TestCase(8, 0)]   // Already at the start of "three" - on to the paragraph above
        [TestCase(15, 14)] // At the start of "four" - the empty paragraph above is a paragraph too
        [TestCase(0, 0)]
        public void GetParagraphStart_ShouldMoveToStartOrPreviousParagraph(int index, int expected)
        {
            Assert.That(TextNavigationHelpers.GetParagraphStart(TEXT, index), Is.EqualTo(expected));
        }

        [TestCase(2, 7)]   // Inside the first paragraph
        [TestCase(7, 13)]  // Already at its end - on to the end of "three"
        [TestCase(13, 14)] // At the end of "three" - the empty paragraph below ends right away
        [TestCase(19, 19)]
        public void GetParagraphEnd_ShouldMoveToEndOrNextParagraph(int index, int expected)
        {
            Assert.That(TextNavigationHelpers.GetParagraphEnd(TEXT, index), Is.EqualTo(expected));
        }

        [TestCase(10, 8, 13)]
        [TestCase(8, 8, 13)]
        [TestCase(14, 14, 14)]
        [TestCase(0, 0, 7)]
        public void GetLineStartAndEnd_ShouldStayOnTheLine(int index, int expectedStart, int expectedEnd)
        {
            Assert.That(TextNavigationHelpers.GetLineStart(TEXT, index), Is.EqualTo(expectedStart));
            Assert.That(TextNavigationHelpers.GetLineEnd(TEXT, index), Is.EqualTo(expectedEnd));
        }

        [Test]
        public void Helpers_ShouldAcceptNewLineBreaks()
        {
            Assert.That(TextNavigationHelpers.GetParagraphEnd("a\nb", 0), Is.EqualTo(1));
            Assert.That(TextNavigationHelpers.GetParagraphStart("a\nb", 3), Is.EqualTo(2));
        }
    }
}
