using System.Diagnostics;
using NUnit.Framework;
using OpenQA.Selenium;
using OpenQA.Selenium.Appium;
using OpenQA.Selenium.Appium.Windows;

namespace Treesi.Native.Tests;

/// <summary>Bounded native steps shared by the workspace and performance fixtures.</summary>
internal static class NativeSteps
{
    public static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Waits until the startup splash has left and the main window accepts input. The splash covers the whole window and
    /// absorbs pointer input while it is shown, so controls found underneath it are not yet usable. Seeing the splash is
    /// optional: a fast startup can remove it before the first poll, and the test progress then says so.
    /// </summary>
    public static void WaitForStartup(WindowsDriver driver, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        var splashSeen = false;
        var state = "no accessible state was read";
        while (clock.Elapsed < timeout)
        {
            try
            {
                if (driver.FindElements(new ByAccessibilityId("StartupSplash")).Count > 0)
                {
                    splashSeen = true;
                    state = "the startup splash was still shown";
                }
                else
                {
                    var compare = driver.FindElements(new ByAccessibilityId("CompareRevisionsButton"));
                    if (compare.Count > 0 && compare[0].Enabled)
                    {
                        if (!splashSeen)
                            TestContext.Progress.WriteLine($"Treesi was ready after {clock.Elapsed.TotalMilliseconds:0} ms without the startup splash being seen.");
                        return;
                    }
                    state = compare.Count == 0 ? "CompareRevisionsButton was not exposed" : "CompareRevisionsButton stayed disabled";
                }
            }
            catch (WebDriverException error) { state = "the accessibility query failed: " + error.Message; }
            Thread.Sleep(100);
        }
        throw new TimeoutException($"Treesi did not finish starting within {timeout.TotalSeconds:0} s: {state}; the startup splash was {(splashSeen ? "seen" : "never seen")}.");
    }

    /// <summary>
    /// Clicks <paramref name="id"/> once it is usable, then waits for the surface it opens and returns the first displayed
    /// match of <paramref name="waitFor"/>. A panel opened by a click is not in the tree yet when the click returns.
    /// </summary>
    public static AppiumElement ClickThenWait(WindowsDriver driver, string id, By waitFor)
    {
        WaitUntil(() => Visible(driver, id) && Element(driver, id).Enabled, id + " was not available");
        Element(driver, id).Click();
        AppiumElement? found = null;
        WaitUntil(() => (found = driver.FindElements(waitFor).FirstOrDefault(item => item.Displayed)) is not null, $"{waitFor} did not appear after {id} was clicked");
        return found!;
    }

    /// <summary>Opens the working-tree comparison from Compare, waiting for the effect of each step.</summary>
    public static void OpenWorkingComparison(WindowsDriver driver)
    {
        WaitUntil(() => Element(driver, "CompareRevisionsButton").Enabled, "Compare did not become enabled");
        Element(driver, "CompareRevisionsButton").Click();
        WaitUntil(() => Visible(driver, "ComparisonTypeSelector"), "the Compare panel did not show ComparisonTypeSelector after Compare was clicked");
        ChoosePickerValue(driver, "ComparisonTypeSelector", "Working tree");
        WaitUntil(() => Visible(driver, "ChangesViewButton") && Element(driver, "ChangesViewButton").Enabled, "the working-tree Compare button did not appear");
        Element(driver, "ChangesViewButton").Click();
    }

    /// <summary>
    /// Commits a value in a searchable picker through its own search field. The driver's element Clear sets the value
    /// pattern, which a list-only picker refuses, and element SendKeys first moves focus back to the picker, so typed text
    /// would never reach the search field. Native keys go to whatever has focus instead.
    /// </summary>
    public static void ChoosePickerValue(WindowsDriver driver, string id, string value)
    {
        WaitUntil(() => Visible(driver, id) && Element(driver, id).Enabled, id + " was not available");
        driver.ExecuteScript("windows: setFocus", new Dictionary<string, object> { ["elementId"] = Element(driver, id).Id });
        // F4 opens the picker, which then moves focus to its search field; the pause lets that focus land before typing.
        driver.ExecuteScript("windows: keys", new Dictionary<string, object>
        {
            ["actions"] = new object[]
            {
                new Dictionary<string, object> { ["virtualKeyCode"] = 0x73 },
                new Dictionary<string, object> { ["pause"] = 300 },
                new Dictionary<string, object> { ["text"] = value },
                new Dictionary<string, object> { ["virtualKeyCode"] = 0x0D }
            }
        });
        WaitUntil(() => Element(driver, id).GetAttribute("Value") == value, $"{id} did not commit \"{value}\"");
    }

    private static AppiumElement Element(WindowsDriver driver, string id) => driver.FindElement(new ByAccessibilityId(id));
    private static bool Visible(WindowsDriver driver, string id) => driver.FindElements(new ByAccessibilityId(id)).Any(item => item.Displayed);

    private static void WaitUntil(Func<bool> predicate, string failure)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < StepTimeout)
        {
            try { if (predicate()) return; }
            catch (WebDriverException) { }
            Thread.Sleep(100);
        }
        throw new TimeoutException($"Within {StepTimeout.TotalSeconds:0} s, {failure}.");
    }
}
