using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class DockPreviewCaptionTests
{
    [TestMethod]
    [DataRow(" Google Chrome ", "google chrome", null)]
    [DataRow("Research - Google Chrome", "Google Chrome", "Research")]
    [DataRow("Issue – Visual Studio Code", "Visual Studio Code", "Issue")]
    [DataRow("Current build — Блокнот", "Блокнот", "Current build")]
    [DataRow("How to use Google Chrome", "Google Chrome", "How to use Google Chrome")]
    [DataRow("Release - Notes - Google Chrome", "Google Chrome", "Release - Notes")]
    [DataRow("Scratchpad - Another App", "Google Chrome", "Scratchpad - Another App")]
    [DataRow("Readme", "Glaze Shell", "Readme")]
    public void RemovesOnlyDuplicatedApplicationName(string title, string applicationName, string? expected)
    {
        Assert.AreEqual(expected, DockPreviewCaption.ForWindow(title, applicationName));
    }
}
