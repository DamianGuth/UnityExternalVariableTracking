using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace VariableMonitor.Tests
{
    public sealed class RegisteredObjectCollectorTests
    {
        private MonitorSettings settings;

        [SetUp]
        public void SetUp()
        {
            MonitorRegistry.Clear();
            settings = ScriptableObject.CreateInstance<MonitorSettings>();
        }

        [TearDown]
        public void TearDown()
        {
            MonitorRegistry.Clear();
            UnityEngine.Object.DestroyImmediate(settings);
        }

        private MonitorSnapshot Capture(int maximum = 256)
        {
            var snapshot = new MonitorSnapshot();
            var metadata = new MonitorMembers();
            RegisteredObjectCollector.CaptureInto(snapshot, new MonitorValueReader(settings, metadata), metadata, maximum);
            return snapshot;
        }

        [Test]
        public void AnnotatedOrdinaryObjectsAppearWithoutAnySceneComponent()
        {
            var target = new State();
            using (MonitorRegistry.Register(target, "Worker A"))
            {
                var registered = Capture().objects.Single();
                Assert.AreEqual("Registered Objects", registered.scene);
                Assert.AreEqual("Worker A", registered.path);
                Assert.AreEqual(typeof(State).FullName, registered.type);
                StringAssert.StartsWith("registered:", registered.id);
                Assert.IsTrue(registered.members.Any(member => member.label == "Progress" && member.value == "25"));
                Assert.IsFalse(registered.members.Any(member => member.label == "Unmarked"));
            }
            GC.KeepAlive(target);
        }

        [Test]
        public void CollectionsAndGetterErrorsUseTheExistingBoundedReader()
        {
            var target = new State();
            using (MonitorRegistry.Register(target))
            {
                var registered = Capture().objects.Single();
                var dictionary = registered.members.Single(member => member.label == "Inventory");
                Assert.AreEqual("dictionary", dictionary.kind);
                Assert.AreEqual("5", dictionary.children[0].children[1].value);
                Assert.AreEqual("error", registered.members.Single(member => member.label == "Broken").kind);
            }
            GC.KeepAlive(target);
        }

        [Test]
        public void PublishingSnapshotsReplacesValuesAndDisposalRemovesTheObject()
        {
            using (var stream = MonitorRegistry.RegisterSnapshot("Job"))
            {
                StringAssert.Contains("Waiting", Capture().objects.Single().members.Single().value);
                stream.PublishSnapshot(new State { Progress = 75 });
                Assert.IsTrue(Capture().objects.Single().members.Any(member => member.label == "Progress" && member.value == "75"));
                stream.PublishSnapshot(new State { Progress = 100 });
                Assert.IsTrue(Capture().objects.Single().members.Any(member => member.label == "Progress" && member.value == "100"));
            }
            Assert.IsEmpty(Capture().objects);
        }

        [Test]
        public void UnannotatedRegisteredRootsShowAnExplanationInsteadOfReflectingEverything()
        {
            var target = new object();
            using (MonitorRegistry.Register(target)) StringAssert.Contains("No [Monitor]", Capture().objects.Single().members.Single().value);
            GC.KeepAlive(target);
        }

        [Test]
        public void RegisteredObjectLimitsAreVisible()
        {
            using (MonitorRegistry.RegisterSnapshot("First"))
            using (MonitorRegistry.RegisterSnapshot("Second"))
            {
                var snapshot = Capture(1);
                Assert.AreEqual(1, snapshot.objects.Count);
                StringAssert.Contains("limit", snapshot.status);
            }
        }

        [Test]
        public void RegisteredAndSceneObjectsRespectTheSharedProtocolCap()
        {
            using (MonitorRegistry.RegisterSnapshot("Worker"))
            {
                var metadata = new MonitorMembers();
                var snapshot = new MonitorSnapshot();
                for (var index = 0; index < 1024; index++) snapshot.objects.Add(new MonitoredComponent());
                RegisteredObjectCollector.CaptureInto(snapshot, new MonitorValueReader(settings, metadata), metadata, 256);
                Assert.AreEqual(1024, snapshot.objects.Count);
                StringAssert.Contains("limit", snapshot.status);
            }
        }

        [Test]
        public void DisposingOneOfTwoSameNamedInstancesDoesNotRemoveTheOther()
        {
            using (var first = MonitorRegistry.RegisterSnapshot("Worker"))
            using (var second = MonitorRegistry.RegisterSnapshot("Worker"))
            {
                var ids = Capture().objects.Select(item => item.id).ToArray();
                Assert.AreEqual(2, ids.Distinct().Count());
                first.Dispose();
                Assert.AreEqual(ids[1], Capture().objects.Single().id);
            }
        }

        private sealed class State
        {
            [Monitor] public int Progress = 25;
            [Monitor] public Dictionary<string, int> Inventory = new Dictionary<string, int> { { "Coins", 5 } };
            [Monitor] public int Broken => throw new InvalidOperationException("Example failure");
            public string Unmarked = "Not monitored";
        }
    }
}
