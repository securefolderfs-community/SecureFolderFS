using NUnit.Framework;
using SecureFolderFS.Sdk.Helpers;

namespace SecureFolderFS.Tests.SdkTests
{
    [TestFixture]
    public class VaultPathHelpersTests
    {
        [TestCase("Journal", "Attachments/a.png", "Journal/Attachments/a.png")]
        [TestCase("Journal/2026", "../cover.png", "Journal/cover.png")]
        [TestCase("Journal", "./a%20b.png", "Journal/a b.png")]
        [TestCase("Journal", "..\\cover.png", "cover.png")]
        public void ResolveLink_ShouldResolveRelativeToFolder(string folder, string link, string expected)
        {
            Assert.That(VaultPathHelpers.ResolveLink(folder, link), Is.EqualTo(expected));
        }

        [TestCase("Journal", "../../escape.png")]
        [TestCase("Journal", "/absolute.png")]
        [TestCase("Journal", "C:/file.png")]
        [TestCase("Journal", "https://example.com/a.png")]
        [TestCase("Journal", "..")]
        [TestCase("Journal", " ")]
        public void ResolveLink_LeavingVault_ShouldReturnNull(string folder, string link)
        {
            Assert.That(VaultPathHelpers.ResolveLink(folder, link), Is.Null);
        }

        [TestCase("Journal", "Journal/Attachments/a.png", "Attachments/a.png")]
        [TestCase("Journal/2026", "Photos/a.png", "../../Photos/a.png")]
        [TestCase("Journal", "cover.png", "../cover.png")]
        [TestCase("Journal", "journal/a.png", "a.png")]
        public void GetRelativeLink_ShouldRoundTripThroughResolveLink(string folder, string target, string expected)
        {
            var link = VaultPathHelpers.GetRelativeLink(folder, target);

            Assert.That(link, Is.EqualTo(expected));
            Assert.That(VaultPathHelpers.ResolveLink(folder, link), Is.EqualTo(target).IgnoreCase);
        }
    }
}
