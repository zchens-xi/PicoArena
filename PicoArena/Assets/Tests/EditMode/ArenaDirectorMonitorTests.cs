using NUnit.Framework;
using UnityEngine;

namespace PicoArena.Tests.EditMode
{
    public sealed class ArenaDirectorMonitorTests
    {
        [Test]
        public void HeadsetMonitorCanStartBeforeLanDiscovery()
        {
            var host = new GameObject("Director monitor test host");
            try
            {
                var monitor = host.AddComponent<ArenaDirectorMonitor>();
                monitor.Initialize(null, null, null, null);
                monitor.EnterMonitor("", 8765, "4829", useDesktopControls: false);

                Assert.That(monitor.IsActive, Is.True);
                Assert.That(monitor.ServerAddress, Is.Empty);
                Assert.That(monitor.HasRecentRoomList, Is.False);
                Assert.That(monitor.CurrentRoomCode, Is.EqualTo("4829"));

                monitor.ExitMonitor();
                Assert.That(monitor.IsActive, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }
    }
}
