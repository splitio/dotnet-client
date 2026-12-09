using Splitio.Domain;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Splitio.Services.Localhost
{
    public class YamlLocalhostFileService : AbstractLocalhostFileService
    {
        public override ConcurrentDictionary<string, ParsedSplit> ParseSplitFile(string filePath)
        {
            var splits = new ConcurrentDictionary<string, ParsedSplit>();

            var entries = new LocalhostYamlParser(filePath).Parse();

            foreach (var entry in entries)
            {
                var splitToAdd = CreateParsedSplit(entry.FeatureName, Control, new List<ConditionWithLogic>());
                splitToAdd.conditions.Add(CreateCondition(entry.Treatment, entry.Keys));

                if (!string.IsNullOrEmpty(entry.Config))
                {
                    splitToAdd.configurations = new Dictionary<string, string> { { entry.Treatment, entry.Config } };
                }

                if (splits.ContainsKey(entry.FeatureName))
                {
                    var oldSplit = splits[entry.FeatureName];

                    if (oldSplit.configurations != null)
                    {
                        splitToAdd.configurations = splitToAdd.configurations ?? new Dictionary<string, string>();

                        foreach (var conf in oldSplit.configurations)
                            splitToAdd.configurations.Add(conf.Key, conf.Value);
                    }

                    splitToAdd.conditions.AddRange(oldSplit.conditions);
                    splitToAdd.conditions = splitToAdd.conditions.OrderBy(c => c.conditionType).ToList();
                    splits.TryUpdate(entry.FeatureName, splitToAdd, oldSplit);
                }
                else
                {
                    splits.TryAdd(entry.FeatureName, splitToAdd);
                }
            }

            return splits;
        }
    }
}
