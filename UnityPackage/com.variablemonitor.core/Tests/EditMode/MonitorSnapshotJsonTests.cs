using System;
using System.Collections.Generic;
using System.Globalization;
using NUnit.Framework;
using UnityEngine;

namespace VariableMonitor.Tests
{
    public sealed class MonitorSnapshotJsonTests
    {
        [Test]
        public void ProtocolStringsRoundTripWithControlsQuotesAndUnicode()
        {
            var source = Snapshot(Node("\"\\\b\f\n\r\t\0\u001f café 🌟"));
            var json = MonitorSnapshotJson.Serialize(source);
            var decoded = JsonUtility.FromJson<MonitorSnapshot>(json);
            Assert.AreEqual(source.objects[0].members[0].value, decoded.objects[0].members[0].value);
            StringAssert.Contains("\\u0000", json);
            StringAssert.Contains("\\n", json);
        }

        [Test]
        public void AllSupportedWireLevelsAreEncodedWithoutUnitySerialization()
        {
            var root = Node("Deep leaf");
            for (var index = 0; index < MonitorSnapshot.MaximumNodeDepth; index++)
            {
                var parent = Node("");
                parent.children.Add(root);
                root = parent;
            }
            StringAssert.Contains("Deep leaf", MonitorSnapshotJson.Serialize(Snapshot(root)));
        }

        [Test]
        public void OverDepthAndCyclicProtocolDtosAreRejected()
        {
            var cycle = Node("");
            cycle.children.Add(cycle);
            Assert.Throws<InvalidOperationException>(() => MonitorSnapshotJson.Serialize(Snapshot(cycle)));
        }

        [Test]
        public void NumericMetadataIsCultureInvariant()
        {
            var previous = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
                var snapshot = Snapshot(Node("value"));
                snapshot.elapsedSeconds = 1.25;
                StringAssert.Contains("\"elapsedSeconds\":1.25", MonitorSnapshotJson.Serialize(snapshot));
            }
            finally { CultureInfo.CurrentCulture = previous; }
        }

        [Test]
        public void InvalidNumericMetadataAndNullSnapshotsAreRejected()
        {
            Assert.Throws<ArgumentNullException>(() => MonitorSnapshotJson.Serialize(null));
            var snapshot = Snapshot(Node("value"));
            snapshot.elapsedSeconds = double.NaN;
            Assert.Throws<ArgumentException>(() => MonitorSnapshotJson.Serialize(snapshot));
            snapshot.elapsedSeconds = double.PositiveInfinity;
            Assert.Throws<ArgumentException>(() => MonitorSnapshotJson.Serialize(snapshot));
        }

        private static MonitorValue Node(string value)
        {
            return new MonitorValue { id = "next", label = "Next", type = "TestType", kind = "string", value = value };
        }

        private static MonitorSnapshot Snapshot(MonitorValue root)
        {
            return new MonitorSnapshot
            {
                objects = new List<MonitoredComponent> { new MonitoredComponent { members = new List<MonitorValue> { root } } }
            };
        }
    }
}
