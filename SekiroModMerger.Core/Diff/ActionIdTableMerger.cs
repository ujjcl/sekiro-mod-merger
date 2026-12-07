using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SekiroModMerger.Core.Diff;

public static class ActionIdTableMerger {
    private static readonly Regex NumRegex = new(@"^\s*Num\s*=\s*(\d+)\s*$", RegexOptions.Compiled);
    private static readonly Regex EntryRegex = new(@"^\s*(\d+)\s*=\s*""([^""]*)""\s*$", RegexOptions.Compiled);

    private static ReadOnlySpan<byte> TrimTrailingNulls(byte[] data) {
        int len = data.Length;
        while (len > 0 && data[len - 1] == 0) len--;
        return data.AsSpan(0, len);
    }

    public static (byte[] MergedBytes, ConflictReport Report) MergeActionIdTable(
        byte[]? vanillaBytes,
        byte[] modABytes,
        byte[] modBBytes,
        string relPath,
        ConflictPolicy policy = ConflictPolicy.PreferModB,
        string modAName = "Mod A",
        string modBName = "Mod B") {

        var report = new ConflictReport();
        string fileLabel = Path.GetFileName(relPath);
        string nowStr = DateTime.Now.ToString("HH:mm:ss.fff");

        if (TrimTrailingNulls(modABytes).SequenceEqual(TrimTrailingNulls(modBBytes))) {
            return (modBBytes, report);
        }

        if (vanillaBytes != null) {
            var spanV = TrimTrailingNulls(vanillaBytes);
            bool aChanged = !TrimTrailingNulls(modABytes).SequenceEqual(spanV);
            bool bChanged = !TrimTrailingNulls(modBBytes).SequenceEqual(spanV);

            if (aChanged && !bChanged) {
                report.TotalModifiedFieldsClean++;
                report.Changes.Add(new MergeChangeEntry {
                    Kind = ChangeKind.CleanMerge,
                    Domain = ChangeDomain.Animation,
                    TableName = fileLabel,
                    RowID = 0,
                    RowName = fileLabel,
                    FieldName = "Action ID Table",
                    VanillaValue = $"{spanV.Length:N0} B",
                    ModAValue = $"{modABytes.Length:N0} B",
                    ModBValue = "Vanilla",
                    FinalValue = modAName,
                    SourceMod = modAName,
                    Reason = $"Modified only by {modAName}",
                    Timestamp = nowStr
                });
                return (modABytes, report);
            }

            if (!aChanged && bChanged) {
                report.TotalModifiedFieldsClean++;
                report.Changes.Add(new MergeChangeEntry {
                    Kind = ChangeKind.CleanMerge,
                    Domain = ChangeDomain.Animation,
                    TableName = fileLabel,
                    RowID = 0,
                    RowName = fileLabel,
                    FieldName = "Action ID Table",
                    VanillaValue = $"{spanV.Length:N0} B",
                    ModAValue = "Vanilla",
                    ModBValue = $"{modBBytes.Length:N0} B",
                    FinalValue = modBName,
                    SourceMod = modBName,
                    Reason = $"Modified only by {modBName}",
                    Timestamp = nowStr
                });
                return (modBBytes, report);
            }
        }

        var parsedV = vanillaBytes != null ? ParseTable(vanillaBytes) : null;
        var parsedA = ParseTable(modABytes);
        var parsedB = ParseTable(modBBytes);

        if (parsedA.Entries.Count == 0 || parsedB.Entries.Count == 0) {
            return (policy == ConflictPolicy.PreferModB ? modBBytes : modABytes, report);
        }

        var mapV = parsedV?.Entries ?? new Dictionary<int, string>();
        var mapA = parsedA.Entries;
        var mapB = parsedB.Entries;

        var allIds = mapV.Keys.Union(mapA.Keys).Union(mapB.Keys).OrderBy(id => id).ToList();
        var mergedEntries = new SortedDictionary<int, string>();

        foreach (int id in allIds) {
            bool inV = mapV.TryGetValue(id, out var valV);
            bool inA = mapA.TryGetValue(id, out var valA);
            bool inB = mapB.TryGetValue(id, out var valB);

            if (inA && !inV && !inB) {
                mergedEntries[id] = valA!;
                report.TotalAddedRowsModA++;
                report.Changes.Add(new MergeChangeEntry {
                    Kind = ChangeKind.AddedRow,
                    Domain = ChangeDomain.Animation,
                    TableName = fileLabel,
                    RowID = id,
                    RowName = valA!,
                    FieldName = "Action ID",
                    VanillaValue = "(None)",
                    ModAValue = valA!,
                    ModBValue = "(None)",
                    FinalValue = valA!,
                    SourceMod = modAName,
                    Reason = $"Added by {modAName}",
                    Timestamp = nowStr
                });
                continue;
            }

            if (inB && !inV && !inA) {
                mergedEntries[id] = valB!;
                report.TotalAddedRowsModB++;
                report.Changes.Add(new MergeChangeEntry {
                    Kind = ChangeKind.AddedRow,
                    Domain = ChangeDomain.Animation,
                    TableName = fileLabel,
                    RowID = id,
                    RowName = valB!,
                    FieldName = "Action ID",
                    VanillaValue = "(None)",
                    ModAValue = "(None)",
                    ModBValue = valB!,
                    FinalValue = valB!,
                    SourceMod = modBName,
                    Reason = $"Added by {modBName}",
                    Timestamp = nowStr
                });
                continue;
            }

            if (inV) {
                bool aDiff = inA && !string.Equals(valA, valV, StringComparison.Ordinal);
                bool bDiff = inB && !string.Equals(valB, valV, StringComparison.Ordinal);

                if (!aDiff && !bDiff) {
                    mergedEntries[id] = valV!;
                } else if (aDiff && !bDiff) {
                    mergedEntries[id] = valA!;
                    report.TotalModifiedFieldsClean++;
                } else if (!aDiff && bDiff) {
                    mergedEntries[id] = valB!;
                    report.TotalModifiedFieldsClean++;
                } else if (string.Equals(valA, valB, StringComparison.Ordinal)) {
                    mergedEntries[id] = valA!;
                    report.TotalModifiedFieldsClean++;
                } else {
                    string chosen = (policy == ConflictPolicy.PreferModB) ? valB! : valA!;
                    string winner = (policy == ConflictPolicy.PreferModB) ? modBName : modAName;
                    mergedEntries[id] = chosen;
                    report.Conflicts.Add(new FieldConflict {
                        Domain = ChangeDomain.Animation,
                        ParamName = fileLabel,
                        RowID = id,
                        RowName = $"ID {id}",
                        FieldName = "Action Name",
                        VanillaValue = valV,
                        ModAValue = valA,
                        ModBValue = valB,
                        ResolvedValue = chosen,
                        ChosenSource = winner
                    });
                    report.Changes.Add(new MergeChangeEntry {
                        Kind = ChangeKind.ConflictResolved,
                        Domain = ChangeDomain.Animation,
                        TableName = fileLabel,
                        RowID = id,
                        RowName = $"ID {id}",
                        FieldName = "Action Name",
                        VanillaValue = valV ?? "(None)",
                        ModAValue = valA ?? "(None)",
                        ModBValue = valB ?? "(None)",
                        FinalValue = chosen,
                        SourceMod = winner,
                        Reason = $"Conflict resolved in favor of {winner}",
                        Timestamp = nowStr
                    });
                }
                continue;
            }

            if (inA && inB) {
                if (string.Equals(valA, valB, StringComparison.Ordinal)) {
                    mergedEntries[id] = valA!;
                    report.TotalAddedRowsModA++;
                } else {
                    string chosen = (policy == ConflictPolicy.PreferModB) ? valB! : valA!;
                    string winner = (policy == ConflictPolicy.PreferModB) ? modBName : modAName;
                    mergedEntries[id] = chosen;
                    report.Conflicts.Add(new FieldConflict {
                        Domain = ChangeDomain.Animation,
                        ParamName = fileLabel,
                        RowID = id,
                        RowName = $"ID {id}",
                        FieldName = "Action ID",
                        VanillaValue = null,
                        ModAValue = valA,
                        ModBValue = valB,
                        ResolvedValue = chosen,
                        ChosenSource = winner
                    });
                    report.Changes.Add(new MergeChangeEntry {
                        Kind = ChangeKind.ConflictResolved,
                        Domain = ChangeDomain.Animation,
                        TableName = fileLabel,
                        RowID = id,
                        RowName = $"ID {id}",
                        FieldName = "Action ID",
                        VanillaValue = "(None)",
                        ModAValue = valA ?? "(None)",
                        ModBValue = valB ?? "(None)",
                        FinalValue = chosen,
                        SourceMod = winner,
                        Reason = $"Conflict resolved in favor of {winner}",
                        Timestamp = nowStr
                    });
                }
            }
        }

        var headerLines = (policy == ConflictPolicy.PreferModB ? parsedB.HeaderLines : parsedA.HeaderLines);
        if (headerLines.Count == 0 && parsedV != null) headerLines = parsedV.HeaderLines;

        int numCount = mergedEntries.Count > 0 ? Math.Max(mergedEntries.Count, mergedEntries.Keys.Max()) : 0;

        var sb = new StringBuilder(Math.Max(modABytes.Length, modBBytes.Length) + 1024);
        foreach (var h in headerLines) {
            sb.Append(h).Append('\n');
        }
        sb.Append($"Num  = {numCount}\n");
        foreach (var kv in mergedEntries) {
            string idCol = kv.Key.ToString().PadRight(4);
            sb.Append($"{idCol} = \"{kv.Value}\"\n");
        }

        byte[] outBytes = Encoding.Latin1.GetBytes(sb.ToString());
        return (outBytes, report);
    }

    private sealed class ParsedActionTable {
        public List<string> HeaderLines { get; } = new();
        public Dictionary<int, string> Entries { get; } = new();
    }

    private static ParsedActionTable ParseTable(byte[] rawBytes) {
        var result = new ParsedActionTable();
        var trimmed = TrimTrailingNulls(rawBytes);
        string text = Encoding.Latin1.GetString(trimmed);
        var lines = text.Split('\n');

        bool seenNumOrEntry = false;
        foreach (var rawLine in lines) {
            string line = rawLine.TrimEnd('\r');

            if (!seenNumOrEntry) {
                if (NumRegex.IsMatch(line)) {
                    seenNumOrEntry = true;
                    continue;
                }
                var emEarly = EntryRegex.Match(line);
                if (emEarly.Success) {
                    seenNumOrEntry = true;
                    if (int.TryParse(emEarly.Groups[1].Value, out int id)) {
                        result.Entries[id] = emEarly.Groups[2].Value;
                    }
                    continue;
                }
                result.HeaderLines.Add(line);
                continue;
            }

            var em = EntryRegex.Match(line);
            if (em.Success && int.TryParse(em.Groups[1].Value, out int entryId)) {
                result.Entries[entryId] = em.Groups[2].Value;
            }
        }

        return result;
    }
}
