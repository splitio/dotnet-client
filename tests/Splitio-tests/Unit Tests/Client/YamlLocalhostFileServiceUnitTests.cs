using Microsoft.VisualStudio.TestTools.UnitTesting;
using Splitio.Domain;
using Splitio.Services.Localhost;
using System;
using System.IO;
using System.Linq;

namespace Splitio_Tests.Unit_Tests.Client
{
    [TestClass]
    public class YamlLocalhostFileServiceUnitTests
    {
        private YamlLocalhostFileService _service;

        [TestInitialize]
        public void Initialize()
        {
            _service = new YamlLocalhostFileService();
        }

        [TestMethod]
        public void ParseSplitFile_WithRepeatedFeatures_PreservesConditionOrderAndConfigurations()
        {
            var yaml = string.Join("\n", new[]
            {
                "- my_feature:",
                "    treatment: \"off\"",
                "- my_feature:",
                "    treatment: \"on\"",
                "    keys: \"key\"",
                "    config: \"{\\\"desc\\\":\\\"on\\\"}\"",
                "- my_feature:",
                "    treatment: \"blue\"",
                "    keys: [\"key_1\", 'key_2', key_3, ]"
            });

            var splits = Parse(yaml);

            Assert.AreEqual(1, splits.Count);
            var feature = splits["my_feature"];
            Assert.AreEqual("control", feature.defaultTreatment);
            Assert.AreEqual(3, feature.conditions.Count);
            CollectionAssert.AreEqual(new[] { "blue", "on", "off" }, feature.conditions.Select(c => c.partitions.Single().treatment).ToArray());
            CollectionAssert.AreEqual(new[] { ConditionType.WHITELIST, ConditionType.WHITELIST, ConditionType.ROLLOUT }, feature.conditions.Select(c => c.conditionType).ToArray());
            Assert.AreEqual("whitelisted key_1, key_2, key_3", feature.conditions[0].label);
            Assert.AreEqual("{\"desc\":\"on\"}", feature.configurations["on"]);
            Assert.IsFalse(feature.configurations.ContainsKey("off"));
        }

        [TestMethod]
        public void ParseSplitFile_WithBlockKeysAndBlockScalars_ParsesValues()
        {
            var yaml = string.Join("\n", new[]
            {
                "- block_keys:",
                "    treatment: 'on'",
                "    keys:",
                "      - 'key:1'",
                "      - key#2 # a comment",
                "      - \"key 3\"",
                "- literal_config:",
                "    treatment: \"on\"",
                "    config: |-",
                "      {\"desc\":",
                "       \"literal\"}",
                "- folded_config:",
                "    treatment: \"on\"",
                "    config: >-",
                "      {\"desc\":",
                "      \"folded\"}",
                "- clipped_config:",
                "    treatment: \"on\"",
                "    config: |",
                "      {\"desc\":\"clipped\"}",
                "- folded_paragraphs:",
                "    treatment: \"on\"",
                "    config: >-",
                "      first line",
                "      second line",
                "",
                "      next paragraph",
                "- indentless_keys:",
                "    treatment: \"on\"",
                "    keys:",
                "    - alice",
                "    - bob",
                "- tabbed_config:",
                "    treatment: \"on\"",
                "    config: |-",
                "      {",
                "      \t\"desc\": \"tabbed\"",
                "      }"
            });

            var splits = Parse(yaml);

            Assert.AreEqual("whitelisted key:1, key#2, key 3", splits["block_keys"].conditions.Single().label);
            Assert.AreEqual("{\"desc\":\n \"literal\"}", splits["literal_config"].configurations["on"]);
            Assert.AreEqual("{\"desc\": \"folded\"}", splits["folded_config"].configurations["on"]);
            Assert.AreEqual("{\"desc\":\"clipped\"}\n", splits["clipped_config"].configurations["on"]);
            Assert.AreEqual("first line second line\nnext paragraph", splits["folded_paragraphs"].configurations["on"]);
            Assert.AreEqual("whitelisted alice, bob", splits["indentless_keys"].conditions.Single().label);
            Assert.AreEqual("{\n\t\"desc\": \"tabbed\"\n}", splits["tabbed_config"].configurations["on"]);
        }

        [TestMethod]
        public void ParseSplitFile_WithQuotesCommentsDocumentMarkersAndCrLf_ParsesValues()
        {
            var yaml = string.Join("\n", new[]
            {
                "---",
                "- \"feature:quoted\":",
                "    treatment: \"on\" # treatment comment",
                "    keys: [\"double,key\", 'single # key', plain#key, O'Brien, bob\"admin, plain:colon, foo:'bar, foo:\"bar, -'dash]",
                "    config: '{\"desc\":\"# value\"}'",
                "- escaped:",
                "    treatment: \"\\u006f\\u006e\"",
                "    config: \"\\u007B\\u007D\"",
                "- unicode:",
                "    treatment: \"\\U0001F600\"",
                "..."
            }).Replace("\n", "\r\n");

            var splits = Parse(yaml);

            Assert.IsTrue(splits.ContainsKey("feature:quoted"));
            var feature = splits["feature:quoted"];
            Assert.AreEqual("whitelisted double,key, single # key, plain#key, O'Brien, bob\"admin, plain:colon, foo:'bar, foo:\"bar, -'dash", feature.conditions.Single().label);
            Assert.AreEqual("{\"desc\":\"# value\"}", feature.configurations["on"]);
            Assert.AreEqual("on", splits["escaped"].conditions.Single().partitions.Single().treatment);
            Assert.AreEqual("{}", splits["escaped"].configurations["on"]);
            Assert.AreEqual(char.ConvertFromUtf32(0x1F600), splits["unicode"].conditions.Single().partitions.Single().treatment);
        }

        [TestMethod]
        public void ParseSplitFile_WithEmptyInlineKeys_PreservesEmptyWhitelist()
        {
            var splits = Parse("- empty_keys:\n    treatment: \"on\"\n    keys: []");

            var condition = splits["empty_keys"].conditions.Single();
            Assert.AreEqual(ConditionType.WHITELIST, condition.conditionType);
            Assert.AreEqual("whitelisted ", condition.label);
            Assert.IsFalse(condition.matcher.Match(new Key("any", null), null));
        }

        [DataTestMethod]
        [DataRow("")]
        [DataRow("feature: \"on\"")]
        [DataRow("- feature:\n")]
        [DataRow("- feature:\n    treatment: \"on\"\n    keys: [one,,two]")]
        [DataRow("- feature:\n    treatment: \"on\"\n    keys: [alice: admin]")]
        [DataRow("- feature:\n    treatment: \"\\UFFFFFFFF\"")]
        [DataRow("- feature:\n    treatment: \"\\x 4\"")]
        [DataRow("- feature:\n    treatment: \"on\"\n    unsupported: value")]
        [DataRow("- feature:\n    treatment: \"on\"\n    treatment: \"off\"")]
        [DataRow("- feature:\n    treatment: *alias")]
        [DataRow("- feature:\n    treatment: \"\\U00110000\"")]
        [DataRow("- feature:\n    treatment: \"on\"\n    config: &anchor value")]
        [DataRow("- feature:\n    treatment: \"on\"\n    keys:\n      - one\n     - two")]
        [DataRow("- feature:\n\ttreatment: \"on\"")]
        [DataRow("---\n- first:\n    treatment: \"on\"\n---\n- second:\n    treatment: \"off\"")]
        public void ParseSplitFile_WithMalformedOrUnsupportedInput_ThrowsFormatException(string yaml)
        {
            Assert.ThrowsException<FormatException>(() => Parse(yaml));
        }

        [TestMethod]
        public void ParseSplitFile_WithSelfAliasingMappingKey_ThrowsCatchableException()
        {
            var exception = Assert.ThrowsException<FormatException>(() => Parse("? &a [*a]\n: value\n"));

            StringAssert.Contains(exception.Message, "line 1");
        }

        [TestMethod]
        public void ParseSplitFile_WithDeeplyNestedInput_ThrowsCatchableException()
        {
            var yaml = "- feature:\n    treatment: \"on\"\n    keys: [" + new string('[', 1000) + new string(']', 1000) + "]";

            Assert.ThrowsException<FormatException>(() => Parse(yaml));
        }

        private System.Collections.Concurrent.ConcurrentDictionary<string, ParsedSplit> Parse(string yaml)
        {
            var filePath = Path.Combine(Path.GetTempPath(), $"splitio-parser-{Guid.NewGuid():N}.yaml");
            try
            {
                File.WriteAllText(filePath, yaml);
                return _service.ParseSplitFile(filePath);
            }
            finally
            {
                File.Delete(filePath);
            }
        }
    }
}
