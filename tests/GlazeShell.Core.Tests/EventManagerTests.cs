using GlazeShell.Core.Diagnostics;
using GlazeShell.Core.Events;
using GlazeShell.Core.Models;
using GlazeShell.Core.Services;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class EventManagerTests
{
    [TestMethod]
    public void PublishedEventReachesSubscriber()
    {
        var eventManager = new EventManager();
        var received = new List<WindowOpened>();
        using var subscription = eventManager.Subscribe<WindowOpened>(received.Add);
        var window = new WindowInfo("window-1", "Glaze Shell", 1234);

        eventManager.Publish(new WindowOpened(window));

        Assert.HasCount(1, received);
        Assert.AreSame(window, received[0].Window);
    }

    [TestMethod]
    public void DisposedSubscriptionStopsDelivery()
    {
        var eventManager = new EventManager();
        var received = new List<SettingsChanged>();
        var subscription = eventManager.Subscribe<SettingsChanged>(received.Add);

        subscription.Dispose();
        eventManager.Publish(new SettingsChanged(UserSettings.CreateDefault()));

        Assert.IsEmpty(received);
    }

    [TestMethod]
    public void HasSubscribersIsFalseWhenNoSubscribers()
    {
        var manager = new EventManager(_ => { });
        Assert.IsFalse(manager.HasSubscribers<WindowOpened>());
    }

    [TestMethod]
    public void SubscriptionDisposedDuringPublicationIsNotCalledFromSnapshot()
    {
        var manager = new EventManager();
        IDisposable? closingWindowSubscription = null;
        using var ownerSubscription = manager.Subscribe<SettingsChanged>(_ => closingWindowSubscription?.Dispose());
        var calls = 0;
        using var windowSubscription = manager.Subscribe<SettingsChanged>(_ => calls++);
        closingWindowSubscription = windowSubscription;

        manager.Publish(new SettingsChanged(UserSettings.CreateDefault()));

        Assert.AreEqual(0, calls);
    }

    [TestMethod]
    public void NewSubscriberOnlyReceivesSubsequentPublications()
    {
        var manager = new EventManager();
        var value = new SettingsChanged(UserSettings.CreateDefault());
        IDisposable? late = null;
        var count = 0;
        using var early = manager.Subscribe<SettingsChanged>(_ => late ??= manager.Subscribe<SettingsChanged>(_ => count++));
        try
        {
            manager.Publish(value);
            Assert.AreEqual(0, count);
            manager.Publish(value);
            Assert.AreEqual(1, count);
        }
        finally
        {
            late?.Dispose();
        }
    }

    [TestMethod]
    public void HasSubscribersIsTrueWhenSubscriberExists()
    {
        var manager = new EventManager(_ => { });
        using var subscription = manager.Subscribe<WindowOpened>(_ => { });
        Assert.IsTrue(manager.HasSubscribers<WindowOpened>());
    }

    [TestMethod]
    public void HasSubscribersIsFalseAfterSubscriptionDisposed()
    {
        var manager = new EventManager(_ => { });
        var subscription = manager.Subscribe<WindowOpened>(_ => { });
        subscription.Dispose();
        Assert.IsFalse(manager.HasSubscribers<WindowOpened>());
    }

    [TestMethod]
    public void HasSubscribersChecksExactTypeOnly()
    {
        var manager = new EventManager(_ => { });
        using var subscription = manager.Subscribe<SettingsChanged>(_ => { });
        Assert.IsFalse(manager.HasSubscribers<WindowOpened>());
        Assert.IsTrue(manager.HasSubscribers<SettingsChanged>());
    }

    [TestMethod]
    public void SubscriberFailureIsRoutedToExceptionHandler()
    {
        var failures = new List<Exception>();
        var eventManager = new EventManager(failures.Add);
        using var subscription = eventManager.Subscribe<SettingsChanged>(
            _ => throw new InvalidOperationException("subscriber failure"));

        eventManager.Publish(new SettingsChanged(UserSettings.CreateDefault()));

        Assert.HasCount(1, failures);
        Assert.AreEqual("subscriber failure", failures[0].Message);
    }

    [TestMethod]
    public void LatencyRecorderCapturesDispatch()
    {
        var recorder = new EventLatencyRecorder();
        var eventManager = new EventManager(_ => { }, recorder);
        using var subscription = eventManager.Subscribe<WindowOpened>(_ => { });

        eventManager.Publish(new WindowOpened(new WindowInfo("window-1", "Glaze Shell", 1234)));

        var stats = recorder.Snapshot();
        Assert.AreEqual(1L, stats.Count);
        Assert.IsGreaterThanOrEqualTo(TimeSpan.Zero, stats.Minimum);
    }

    [TestMethod]
    public void PublicationWithoutSubscribersIsNotMeasured()
    {
        var recorder = new EventLatencyRecorder();
        var eventManager = new EventManager(_ => { }, recorder);

        eventManager.Publish(new WindowOpened(new WindowInfo("window-1", "Glaze Shell", 1234)));

        Assert.AreEqual(0L, recorder.Snapshot().Count);
    }
}
