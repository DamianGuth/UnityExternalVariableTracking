using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace VariableMonitor.Tests
{
    public sealed class MonitorValueReaderTests
    {
        private MonitorSettings settings;
        private MonitorMembers members;

        [SetUp]
        public void SetUp()
        {
            settings = ScriptableObject.CreateInstance<MonitorSettings>();
            members = new MonitorMembers();
        }

        [TearDown]
        public void TearDown() { UnityEngine.Object.DestroyImmediate(settings); }

        private MonitorValue Read(object value)
        {
            return new MonitorValueReader(settings, members).Read(value, value?.GetType() ?? typeof(object), "test", "Test");
        }

        [Test]
        public void ListsExposeEntriesAndNulls()
        {
            var result = Read(new List<string> { "hello", null });
            Assert.AreEqual("list", result.kind);
            Assert.AreEqual("hello", result.children[0].value);
            Assert.AreEqual("null", result.children[1].kind);
        }

        [Test]
        public void DictionariesPreserveNonStringKeysAndNestedValues()
        {
            var result = Read(new Dictionary<int, List<string>> { { 42, new List<string> { "enemy" } } });
            Assert.AreEqual("dictionary", result.kind);
            var entry = result.children.Single();
            Assert.AreEqual("42", entry.children[0].value);
            Assert.AreEqual(typeof(int).FullName, entry.children[0].type);
            Assert.AreEqual("enemy", entry.children[1].children[0].value);
        }

        [Test]
        public void SelfReferencesAreBounded()
        {
            var value = new List<object>();
            value.Add(value);
            Assert.AreEqual("Circular reference", Read(value).children[0].value);
        }

        [Test]
        public void SharedReferencesAreNotMistakenForCycles()
        {
            var child = new Data { value = 2 };
            var result = Read(new List<Data> { child, child });
            Assert.AreEqual("object", result.children[0].kind);
            Assert.AreEqual("object", result.children[1].kind);
        }

        [Test]
        public void CollectionsAndStringsAreVisiblyTruncated()
        {
            settings.maxCollectionEntries = 1;
            var result = Read(new[] { 1, 2 });
            Assert.AreEqual("truncated", result.children[1].kind);
            settings.maxStringLength = 3;
            StringAssert.Contains("[truncated]", Read("abcdef").value);
        }

        [Test]
        public void DepthAndNodeLimitsAreEnforced()
        {
            settings.maxDepth = 1;
            Assert.AreEqual("truncated", Read(new List<object> { new Data() }).children[0].kind);
            settings.maxNodes = 2;
            var result = Read(new[] { 1, 2, 3 });
            Assert.AreEqual(2, result.children.Count);
            Assert.AreEqual("truncated", result.children[1].kind);
        }

        [Test]
        public void ConfiguredDepthAboveTenIsPreservedAndTraversed()
        {
            settings.maxDepth = 20;
            settings.Sanitize();
            Assert.AreEqual(20, settings.maxDepth);
            object source = "deep value";
            for (var index = 0; index < 20; index++) source = new List<object> { source };
            var result = Read(source);
            for (var index = 0; index < 20; index++) result = result.children.Single();
            Assert.AreEqual("deep value", result.value);
        }

        [Test]
        public void MaximumDepthAllowsSixtyFourNestedDictionaries()
        {
            settings.maxDepth = MonitorSettings.MaximumDepth;
            settings.Sanitize();
            Assert.AreEqual(64, settings.maxDepth);
            object source = "deep dictionary value";
            for (var index = 0; index < settings.maxDepth; index++) source = new Dictionary<string, object> { { "next", source } };
            var result = Read(source);
            for (var index = 0; index < settings.maxDepth; index++) result = result.children.Single().children[1];
            Assert.AreEqual("deep dictionary value", result.value);
        }

        [Test]
        public void DepthSettingsKeepTheirSafetyBounds()
        {
            settings.maxDepth = int.MaxValue;
            settings.Sanitize();
            Assert.AreEqual(MonitorSettings.MaximumDepth, settings.maxDepth);
            settings.maxDepth = -1;
            settings.Sanitize();
            Assert.AreEqual(1, settings.maxDepth);
        }

        [Test]
        public void PrivateInheritedFieldsAreDiscoveredButStaticsAndIndexersAreNot()
        {
            var found = members.Get(typeof(Derived));
            Assert.IsTrue(found.Any(member => member.Label == "Base secret"));
            Assert.IsTrue(found.Any(member => member.Label == "Count"));
            Assert.IsFalse(found.Any(member => member.Label == "Static" || member.Label == "Item"));
        }

        [Test]
        public void GetterExceptionsBecomePerMemberErrors()
        {
            var member = members.Get(typeof(Derived)).Single(item => item.Label == "Broken");
            var result = new MonitorValueReader(settings, members).ReadMember(new Derived(), member);
            Assert.AreEqual("error", result.kind);
            StringAssert.Contains("InvalidOperationException", result.value);
        }

        [Test]
        public void NestedUnannotatedGettersAreNeverInvoked()
        {
            var result = Read(new Data { value = 7 });
            Assert.AreEqual("7", result.children.Single().value);
        }

        [Test]
        public void VectorsUseFieldsInsteadOfRecursiveUnityProperties()
        {
            var result = Read(new Vector3(1, 2, 3));
            Assert.AreEqual(3, result.children.Count);
            Assert.IsTrue(result.children.Any(node => node.label == "x" && node.value == "1"));
        }

        [Test]
        public void DestroyedUnityReferencesAreSafe()
        {
            var gameObject = new GameObject("Test");
            UnityEngine.Object.DestroyImmediate(gameObject);
            Assert.AreEqual("null (destroyed)", Read(gameObject).value);
        }

        [Test]
        public void LargeIntegersAndNonFiniteNumbersRemainExactStrings()
        {
            Assert.AreEqual("18446744073709551615", Read(ulong.MaxValue).value);
            Assert.AreEqual("NaN", Read(float.NaN).value);
            Assert.AreEqual("Infinity", Read(double.PositiveInfinity).value);
        }

        [Test]
        public void SnapshotJsonContainsOnlyBoundedDtos()
        {
            var snapshot = new MonitorSnapshot { session = "test", project = "Test", sequence = 1 };
            snapshot.objects.Add(new MonitoredComponent { id = "1", members = new List<MonitorValue> { Read(new Dictionary<string, int> { { "health", 100 } }) } });
            var decoded = JsonUtility.FromJson<MonitorSnapshot>(MonitorSnapshotJson.Serialize(snapshot));
            Assert.AreEqual("100", decoded.objects[0].members[0].children[0].children[1].value);
        }

        private class Data
        {
            public int value;
            public int NeverRead => throw new InvalidOperationException("Do not invoke unannotated getters");
        }

        private class Base
        {
            [Monitor("Base secret")] private int secret = 5;
        }

        private class Derived : Base
        {
            [Monitor] public static int Static = 1;
            [Monitor] public int Count => 4;
            [Monitor] public int Broken => throw new InvalidOperationException("Example getter failure");
            [Monitor] public int this[int index] => index;
        }
    }
}
