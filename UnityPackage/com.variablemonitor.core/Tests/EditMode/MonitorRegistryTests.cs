using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace VariableMonitor.Tests
{
    public sealed class MonitorRegistryTests
    {
        [SetUp]
        public void SetUp() { MonitorRegistry.Clear(); }

        [TearDown]
        public void TearDown() { MonitorRegistry.Clear(); }

        [Test]
        public void OrdinaryObjectsExposeOnlyAnnotatedRootMembers()
        {
            var target = new OrdinaryState();
            using (MonitorRegistry.Register(target, "Worker"))
            {
                var registered = MonitorRegistry.GetTargets(10, out var omitted).Single();
                Assert.AreSame(target, registered.Target);
                Assert.AreEqual("Worker", registered.Name);
                Assert.IsFalse(omitted);
                var members = new MonitorMembers().Get(registered.Target.GetType());
                Assert.AreEqual(2, members.Count);
                Assert.IsTrue(members.Any(member => member.Label == "Progress"));
                Assert.IsTrue(members.Any(member => member.Label == "Private status"));
            }
            GC.KeepAlive(target);
        }

        [Test]
        public void RegistrationCanRunOnAWorkerWithoutInvokingGetters()
        {
            var target = new GetterState();
            var task = Task.Run(() => MonitorRegistry.Register(target));
            Assert.IsTrue(task.Wait(TimeSpan.FromSeconds(5)));
            using (task.Result)
            {
                var registered = MonitorRegistry.GetTargets(10, out _).Single();
                Assert.AreEqual(nameof(GetterState), registered.Name);
                Assert.AreEqual(0, target.Reads);
                var member = new MonitorMembers().Get(typeof(GetterState)).Single();
                Assert.AreEqual(Thread.CurrentThread.ManagedThreadId, member.Read(target));
                Assert.AreEqual(1, target.Reads);
            }
        }

        [Test]
        public void ConcurrentRegistrationAndDisposalKeepDistinctInstances()
        {
            var targets = new object[128];
            var handles = new MonitorRegistration[targets.Length];
            Parallel.For(0, targets.Length, index =>
            {
                targets[index] = new object();
                handles[index] = MonitorRegistry.Register(targets[index], "Same name");
            });
            var registered = MonitorRegistry.GetTargets(128, out var omitted);
            Assert.AreEqual(128, registered.Count);
            Assert.AreEqual(128, registered.Select(item => item.Id).Distinct().Count());
            Assert.IsFalse(omitted);
            Parallel.For(0, handles.Length, index => handles[index].Dispose());
            Assert.IsEmpty(MonitorRegistry.GetTargets(128, out _));
            GC.KeepAlive(targets);
        }

        [Test]
        public void SamplingCanRaceRegistrationAndDisposal()
        {
            var writer = Task.Run(() =>
            {
                for (var index = 0; index < 2000; index++)
                {
                    var target = new object();
                    using (MonitorRegistry.Register(target)) { GC.KeepAlive(target); }
                }
            });
            for (var index = 0; index < 2000; index++) MonitorRegistry.GetTargets(16, out _);
            Assert.IsTrue(writer.Wait(TimeSpan.FromSeconds(5)));
            Assert.IsEmpty(MonitorRegistry.GetTargets(16, out _));
        }

        [Test]
        public void UnregisterUsesReferenceIdentityAndRemovesAllViewsOfThatInstance()
        {
            var first = new EqualState();
            var second = new EqualState();
            MonitorRegistry.Register(first, "First");
            MonitorRegistry.Register(first, "Another view");
            using (MonitorRegistry.Register(second, "Second"))
            {
                Assert.IsTrue(MonitorRegistry.Unregister(first));
                Assert.IsFalse(MonitorRegistry.Unregister(first));
                Assert.IsFalse(MonitorRegistry.Unregister(null));
                Assert.AreSame(second, MonitorRegistry.GetTargets(10, out _).Single().Target);
            }
        }

        [Test]
        public void DisposalIsIdempotentAndOldHandlesCannotRemoveNewEntries()
        {
            var target = new object();
            var old = MonitorRegistry.Register(target);
            MonitorRegistry.Clear();
            using (MonitorRegistry.Register(target))
            {
                old.Dispose();
                old.Dispose();
                Assert.AreEqual(1, MonitorRegistry.GetTargets(10, out _).Count);
            }
        }

        [Test]
        public void RegistrationDoesNotKeepTheObjectAliveEvenWhenHandleIsRetained()
        {
            var weak = RegisterTemporary(out var handle);
            Collect();
            Assert.IsFalse(weak.TryGetTarget(out _));
            Assert.IsEmpty(MonitorRegistry.GetTargets(10, out _));
            handle.Dispose();
            GC.KeepAlive(handle);
        }

        [Test]
        public void SampleLimitsAreReportedWithoutUnregisteringObjects()
        {
            var targets = new[] { new object(), new object() };
            using (MonitorRegistry.Register(targets[0]))
            using (MonitorRegistry.Register(targets[1]))
            {
                Assert.AreEqual(1, MonitorRegistry.GetTargets(1, out var omitted).Count);
                Assert.IsTrue(omitted);
                Assert.AreEqual(2, MonitorRegistry.GetTargets(2, out omitted).Count);
                Assert.IsFalse(omitted);
                Assert.IsEmpty(MonitorRegistry.GetTargets(0, out omitted));
                Assert.IsTrue(omitted);
            }
            GC.KeepAlive(targets);
        }

        [Test]
        public void NullAndBoxedValueTypesCannotBeRegisteredAsLiveObjects()
        {
            Assert.Throws<ArgumentNullException>(() => MonitorRegistry.Register(null));
            Assert.Throws<ArgumentException>(() => MonitorRegistry.Register(42));
        }

        [Test]
        public void DisplayNamesHaveAProtocolSafeLength()
        {
            var target = new object();
            using (MonitorRegistry.Register(target, new string('x', 5000)))
                Assert.AreEqual(2048, MonitorRegistry.GetTargets(10, out _).Single().Name.Length);
            GC.KeepAlive(target);
        }

        [Test]
        public void SnapshotStreamsRequireANonemptyName()
        {
            Assert.Throws<ArgumentException>(() => MonitorRegistry.RegisterSnapshot(null));
            Assert.Throws<ArgumentException>(() => MonitorRegistry.RegisterSnapshot(" "));
        }

        [Test]
        public void SnapshotStreamsStartEmptyAndKeepOnlyTheLatestPublishedValue()
        {
            using (var stream = MonitorRegistry.RegisterSnapshot("Worker"))
            {
                Assert.IsNull(MonitorRegistry.GetTargets(10, out _).Single().Target);
                var first = new OrdinaryState();
                var second = new OrdinaryState();
                stream.PublishSnapshot(first);
                stream.PublishSnapshot(second);
                Assert.AreSame(second, MonitorRegistry.GetTargets(10, out _).Single().Target);
                stream.PublishSnapshot(null);
                Assert.IsNull(MonitorRegistry.GetTargets(10, out _).Single().Target);
            }
        }

        [Test]
        public void SnapshotPublicationDoesNotReadGetters()
        {
            var target = new GetterState();
            using (var stream = MonitorRegistry.RegisterSnapshot("Worker"))
            {
                Task.Run(() => stream.PublishSnapshot(target)).GetAwaiter().GetResult();
                Assert.AreSame(target, MonitorRegistry.GetTargets(10, out _).Single().Target);
                Assert.AreEqual(0, target.Reads);
            }
        }

        [Test]
        public void ImmutableSnapshotPublicationIsAtomicDuringConcurrentSampling()
        {
            using (var stream = MonitorRegistry.RegisterSnapshot("Worker"))
            {
                stream.PublishSnapshot(new Generation(0));
                var writer = Task.Run(() =>
                {
                    for (var index = 1; index <= 3000; index++) stream.PublishSnapshot(new Generation(index));
                });
                for (var index = 0; index < 1000; index++)
                {
                    var sample = (Generation)MonitorRegistry.GetTargets(1, out _).Single().Target;
                    Assert.AreEqual(sample.First, sample.Second);
                }
                Assert.IsTrue(writer.Wait(TimeSpan.FromSeconds(5)));
                Assert.AreEqual(3000, ((Generation)MonitorRegistry.GetTargets(1, out _).Single().Target).First);
            }
        }

        [Test]
        public void ReplacingAndDisposingSnapshotsReleaseTheirStrongReferences()
        {
            var stream = MonitorRegistry.RegisterSnapshot("Worker");
            var old = PublishTemporary(stream);
            var current = PublishTemporary(stream);
            Collect();
            Assert.IsFalse(old.TryGetTarget(out _));
            Assert.IsTrue(IsAlive(current));
            stream.Dispose();
            Collect();
            Assert.IsFalse(current.TryGetTarget(out _));
        }

        [Test]
        public void PublishingOnADirectRegistrationIsRejected()
        {
            var target = new object();
            using (var registration = MonitorRegistry.Register(target))
                Assert.Throws<InvalidOperationException>(() => registration.PublishSnapshot(new object()));
            GC.KeepAlive(target);
        }

        [Test]
        public void DisposedOrClearedSnapshotHandlesCannotPublishAgain()
        {
            var disposed = MonitorRegistry.RegisterSnapshot("Disposed");
            disposed.Dispose();
            Assert.IsFalse(disposed.TryPublishSnapshot(new object()));
            Assert.Throws<ObjectDisposedException>(() => disposed.PublishSnapshot(new object()));
            var cleared = MonitorRegistry.RegisterSnapshot("Cleared");
            MonitorRegistry.Clear();
            Assert.IsFalse(cleared.TryPublishSnapshot(new object()));
            Assert.Throws<ObjectDisposedException>(() => cleared.PublishSnapshot(new object()));
        }

        [Test]
        public void RegistryCapacityIsBoundedAndClearMakesSpaceAgain()
        {
            for (var index = 0; index < MonitorRegistry.MaximumRegistrations; index++) MonitorRegistry.RegisterSnapshot("Stream " + index);
            Assert.Throws<InvalidOperationException>(() => MonitorRegistry.RegisterSnapshot("Too many"));
            MonitorRegistry.Clear();
            using (MonitorRegistry.RegisterSnapshot("New")) Assert.AreEqual(1, MonitorRegistry.GetTargets(1, out _).Count);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference<object> RegisterTemporary(out MonitorRegistration handle)
        {
            var target = new object();
            handle = MonitorRegistry.Register(target);
            return new WeakReference<object>(target);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference<object> PublishTemporary(MonitorRegistration stream)
        {
            var target = new object();
            stream.PublishSnapshot(target);
            return new WeakReference<object>(target);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsAlive(WeakReference<object> weak) { return weak.TryGetTarget(out _); }

        private static void Collect()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        private sealed class OrdinaryState
        {
            [Monitor] public int Progress = 10;
            [Monitor("Private status")] private string Status => "Working";
            public string Unmarked = "Do not expose root members automatically";
        }

        private sealed class GetterState
        {
            public int Reads;
            [Monitor] public int ReadingThread { get { Reads++; return Thread.CurrentThread.ManagedThreadId; } }
        }

        private sealed class EqualState
        {
            public override bool Equals(object obj) { throw new InvalidOperationException("Never call user Equals during registration."); }
            public override int GetHashCode() { throw new InvalidOperationException("Never hash the monitored object."); }
        }

        private sealed class Generation
        {
            internal readonly int First;
            internal readonly int Second;
            internal Generation(int value) { First = Second = value; }
        }
    }
}
