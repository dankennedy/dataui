using System.Globalization;
using System.Xml.Linq;

namespace DataUi.Core.Plans;

/// <summary>Reads SQL Server showplan XML (SHOWPLAN_XML or STATISTICS XML) into the common plan model.</summary>
public static class SqlServerPlanParser
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";

    public static ExecutionPlan Parse(IReadOnlyList<string> showplanXmlDocuments, PlanMode mode)
    {
        ArgumentNullException.ThrowIfNull(showplanXmlDocuments);
        var statements = new List<PlanStatement>();
        foreach (var xml in showplanXmlDocuments)
        {
            if (string.IsNullOrWhiteSpace(xml))
            {
                continue;
            }

            var document = XDocument.Parse(xml);

            // Conditional statements (IF) nest their branches' statements inside them; each
            // statement with text is listed once, in document order.
            foreach (var element in document.Descendants().Where(IsStatement))
            {
                statements.Add(ParseStatement(element));
            }
        }

        return new ExecutionPlan
        {
            Mode = mode,
            Format = PlanFormat.SqlServerXml,
            Statements = statements,
            Raw = string.Join("\n\n", showplanXmlDocuments),
        };
    }

    private static bool IsStatement(XElement element) =>
        element.Name.Namespace == Ns
        && element.Name.LocalName.StartsWith("Stmt", StringComparison.Ordinal)
        && element.Attribute("StatementText") is not null;

    private static PlanStatement ParseStatement(XElement element)
    {
        // The statement's own QueryPlan, not one belonging to a statement nested inside it.
        var queryPlan = ChildrenStoppingAt(element, "QueryPlan", stopAt: IsStatement).FirstOrDefault();
        var rootElement = queryPlan?.Element(Ns + "RelOp");
        var root = rootElement is null ? null : ParseRelOp(rootElement);
        if (root is not null)
        {
            ExecutionPlan.Number(root);
        }

        var statement = new PlanStatement
        {
            Text = ((string?)element.Attribute("StatementText"))?.Trim() ?? string.Empty,
            Root = root,
            EstimatedCost = Number(element, "StatementSubTreeCost"),
            ExecutionTimeMs = queryPlan is null ? null : Number(queryPlan.Element(Ns + "QueryTimeStats"), "ElapsedTime"),
        };

        Keep(statement.Properties, element, "StatementOptmLevel");
        Keep(statement.Properties, element, "StatementOptmEarlyAbortReason");
        Keep(statement.Properties, element, "CardinalityEstimationModelVersion");
        if (queryPlan is null)
        {
            return statement;
        }

        var grant = queryPlan.Element(Ns + "MemoryGrantInfo");
        Keep(statement.Properties, grant, "GrantedMemory", "GrantedMemoryKB");
        Keep(statement.Properties, grant, "MaxUsedMemory", "MaxUsedMemoryKB");
        var times = queryPlan.Element(Ns + "QueryTimeStats");
        Keep(statement.Properties, times, "ElapsedTime", "ElapsedTimeMs");
        Keep(statement.Properties, times, "CpuTime", "CpuTimeMs");

        if (queryPlan.Element(Ns + "Warnings") is { } warnings)
        {
            statement.Warnings.AddRange(ParseWarnings(warnings));
        }

        foreach (var group in queryPlan.Elements(Ns + "MissingIndexes").Elements(Ns + "MissingIndexGroup"))
        {
            var impact = Number(group, "Impact");
            foreach (var index in group.Elements(Ns + "MissingIndex"))
            {
                statement.MissingIndexes.Add(new MissingIndex(
                    Unquote((string?)index.Attribute("Schema")),
                    Unquote((string?)index.Attribute("Table")) ?? string.Empty,
                    ColumnGroup(index, "EQUALITY"),
                    ColumnGroup(index, "INEQUALITY"),
                    ColumnGroup(index, "INCLUDE"),
                    impact));
            }
        }

        foreach (var parameter in queryPlan.Elements(Ns + "ParameterList").Elements(Ns + "ColumnReference"))
        {
            statement.Parameters.Add(new PlanParameter(
                (string?)parameter.Attribute("Column") ?? string.Empty,
                (string?)parameter.Attribute("ParameterCompiledValue"),
                (string?)parameter.Attribute("ParameterRuntimeValue")));
        }

        return statement;
    }

    private static PlanNode ParseRelOp(XElement relOp)
    {
        var physical = (string?)relOp.Attribute("PhysicalOp") ?? "Unknown";
        var logical = (string?)relOp.Attribute("LogicalOp");

        // The operator-specific element (IndexScan, NestedLoops, Hash…) is the RelOp's child that
        // is not one of the generic ones every RelOp carries.
        var operation = relOp.Elements().FirstOrDefault(child => child.Name.Namespace == Ns && !GenericRelOpChildren.Contains(child.Name.LocalName));
        var item = operation?.Element(Ns + "Object");
        var isLookupSeek = string.Equals((string?)operation?.Attribute("Lookup"), "1", StringComparison.Ordinal)
            || string.Equals((string?)operation?.Attribute("Lookup"), "true", StringComparison.OrdinalIgnoreCase);

        var threads = relOp.Element(Ns + "RunTimeInformation")?.Elements(Ns + "RunTimeCountersPerThread").ToList() ?? [];
        double? actualRows = threads.Count > 0 ? threads.Sum(thread => Number(thread, "ActualRows") ?? 0) : null;
        double? actualExecutions = threads.Count > 0 ? threads.Sum(thread => Number(thread, "ActualExecutions") ?? 0) : null;
        var elapsed = threads.Select(thread => Number(thread, "ActualElapsedms")).OfType<double>().ToList();
        var reads = threads.Select(thread => Number(thread, "ActualLogicalReads")).OfType<double>().ToList();

        // ActualRowsRead (SQL Server 2016 SP1 and later) counts rows a scan or seek read before its
        // residual predicate, so the difference is what the predicate threw away.
        var rowsRead = threads.Select(thread => Number(thread, "ActualRowsRead")).OfType<double>().ToList();
        double? removed = rowsRead.Count > 0 && actualRows is { } produced ? Math.Max(0, rowsRead.Sum() - produced) : null;

        var rebinds = Number(relOp, "EstimateRebinds");
        var rewinds = Number(relOp, "EstimateRewinds");

        var node = new PlanNode
        {
            Operator = physical,
            Detail = logical is not null && !string.Equals(logical, physical, StringComparison.Ordinal) ? logical : null,
            Access = AccessOf(physical, isLookupSeek),
            Schema = Unquote((string?)item?.Attribute("Schema")),
            Table = Unquote((string?)item?.Attribute("Table")),
            Index = Unquote((string?)item?.Attribute("Index")),
            IndexCondition = SeekCondition(operation),
            Predicate = (string?)operation?.Element(Ns + "Predicate")?.Element(Ns + "ScalarOperator")?.Attribute("ScalarString"),
            EstimatedRows = Number(relOp, "EstimateRows"),
            EstimatedExecutions = rebinds is null && rewinds is null ? null : (rebinds ?? 0) + (rewinds ?? 0) + 1,
            EstimatedCost = Number(relOp, "EstimatedTotalSubtreeCost"),
            ActualRows = actualRows,
            RowsRemovedByFilter = removed,
            ActualExecutions = actualExecutions,
            ActualTimeMs = elapsed.Count > 0 ? elapsed.Max() : null,
        };

        Keep(node.Properties, relOp, "Parallel");
        Keep(node.Properties, relOp, "EstimatedExecutionMode");
        Keep(node.Properties, relOp, "EstimateIO");
        Keep(node.Properties, relOp, "EstimateCPU");
        if (threads.Select(thread => (string?)thread.Attribute("ActualExecutionMode")).FirstOrDefault(mode => mode is not null) is { } actualMode)
        {
            node.Properties["ActualExecutionMode"] = actualMode;
        }

        if (reads.Count > 0)
        {
            node.Properties["ActualLogicalReads"] = reads.Sum().ToString(CultureInfo.InvariantCulture);
        }

        if (relOp.Element(Ns + "Warnings") is { } warnings)
        {
            node.Warnings.AddRange(ParseWarnings(warnings));
        }

        foreach (var child in ChildrenStoppingAt(relOp, "RelOp", stopAt: element => element.Name == Ns + "RelOp"))
        {
            node.Children.Add(ParseRelOp(child));
        }

        return node;
    }

    private static readonly HashSet<string> GenericRelOpChildren = new(StringComparer.Ordinal)
    {
        "OutputList", "Warnings", "MemoryFractions", "RunTimeInformation", "RunTimePartitionSummary", "InternalInfo",
    };

    private static PlanAccess AccessOf(string physicalOp, bool isLookupSeek) => physicalOp switch
    {
        "Table Scan" or "Clustered Index Scan" or "Index Scan" or "Columnstore Index Scan" => PlanAccess.Scan,
        "Index Seek" or "Clustered Index Seek" => isLookupSeek ? PlanAccess.Lookup : PlanAccess.Seek,
        "Key Lookup" or "RID Lookup" => PlanAccess.Lookup,
        _ => PlanAccess.None,
    };

    private static string? SeekCondition(XElement? operation)
    {
        if (operation?.Element(Ns + "SeekPredicates") is not { } seekPredicates)
        {
            return null;
        }

        var parts = seekPredicates.Descendants(Ns + "ScalarOperator")
            .Select(scalar => (string?)scalar.Attribute("ScalarString"))
            .OfType<string>()
            .ToList();

        // Seek keys are ranges of column = value pairs; ScalarStrings hold only the value side,
        // so pair each key column with its value where the shape allows.
        var conditions = new List<string>();
        foreach (var range in seekPredicates.Descendants().Where(element => element.Name == Ns + "Prefix" || element.Name == Ns + "StartRange" || element.Name == Ns + "EndRange"))
        {
            var columns = range.Element(Ns + "RangeColumns")?.Elements(Ns + "ColumnReference").Select(ColumnName).ToList() ?? [];
            var values = range.Element(Ns + "RangeExpressions")?.Elements(Ns + "ScalarOperator")
                .Select(scalar => (string?)scalar.Attribute("ScalarString") ?? "?").ToList() ?? [];
            var comparison = ComparisonText((string?)range.Attribute("ScanType"));
            for (var position = 0; position < Math.Min(columns.Count, values.Count); position++)
            {
                conditions.Add($"{columns[position]} {comparison} {values[position]}");
            }
        }

        if (conditions.Count > 0)
        {
            return string.Join(" AND ", conditions);
        }

        return parts.Count > 0 ? string.Join(" AND ", parts) : null;
    }

    private static string ComparisonText(string? scanType) => scanType switch
    {
        "GT" => ">",
        "GE" => ">=",
        "LT" => "<",
        "LE" => "<=",
        "NE" => "<>",
        "IS" => "IS",
        "IsNotNull" => "IS NOT",
        _ => "=",
    };

    private static string ColumnName(XElement columnReference)
    {
        var table = Unquote((string?)columnReference.Attribute("Alias")) ?? Unquote((string?)columnReference.Attribute("Table"));
        var column = Unquote((string?)columnReference.Attribute("Column")) ?? "?";
        return table is null ? column : $"{table}.{column}";
    }

    private static IEnumerable<PlanWarning> ParseWarnings(XElement warnings)
    {
        foreach (var attribute in warnings.Attributes())
        {
            if (!string.Equals(attribute.Value, "true", StringComparison.OrdinalIgnoreCase) && attribute.Value != "1")
            {
                continue;
            }

            yield return attribute.Name.LocalName switch
            {
                "NoJoinPredicate" => new PlanWarning(PlanWarningKind.NoJoinPredicate, "No join predicate: every row of one input is joined to every row of the other."),
                "UnmatchedIndexes" => new PlanWarning(PlanWarningKind.Other, "Filtered indexes could not be used because of parameterisation (UnmatchedIndexes)."),
                _ => new PlanWarning(PlanWarningKind.Other, attribute.Name.LocalName),
            };
        }

        foreach (var element in warnings.Elements())
        {
            switch (element.Name.LocalName)
            {
                case "PlanAffectingConvert":
                    yield return new PlanWarning(
                        PlanWarningKind.ImplicitConversion,
                        $"Type conversion in expression ({(string?)element.Attribute("Expression")}) may affect {ConvertIssueText((string?)element.Attribute("ConvertIssue"))}.");
                    break;
                case "SpillToTempDb":
                    yield return new PlanWarning(
                        PlanWarningKind.Spill,
                        $"Spilled to tempdb{SpillLevel(element)}.");
                    break;
                case "SortSpillDetails" or "HashSpillDetails" or "ExchangeSpillDetails":
                    yield return new PlanWarning(PlanWarningKind.Spill, SpillDetails(element));
                    break;
                case "ColumnsWithNoStatistics":
                    yield return new PlanWarning(
                        PlanWarningKind.MissingStatistics,
                        "No statistics on " + string.Join(", ", element.Elements(Ns + "ColumnReference").Select(ColumnName)) + ".");
                    break;
                case "MemoryGrantWarning":
                    yield return new PlanWarning(
                        PlanWarningKind.MemoryGrant,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"{(string?)element.Attribute("GrantWarningKind") ?? "Memory grant"}: requested {(string?)element.Attribute("RequestedMemory")} KB, granted {(string?)element.Attribute("GrantedMemory")} KB, used {(string?)element.Attribute("MaxUsedMemory")} KB."));
                    break;
                case "Wait":
                    yield return new PlanWarning(
                        PlanWarningKind.Other,
                        $"Waited {(string?)element.Attribute("WaitTime")} ms on {(string?)element.Attribute("WaitType")}.");
                    break;
                default:
                    yield return new PlanWarning(PlanWarningKind.Other, Describe(element));
                    break;
            }
        }
    }

    private static string ConvertIssueText(string? issue) => issue switch
    {
        "Seek Plan" => "the use of an index seek (the predicate is not SARGable)",
        "Cardinality Estimate" => "the cardinality estimate",
        null => "the plan",
        _ => issue,
    };

    private static string SpillLevel(XElement spill)
    {
        var level = (string?)spill.Attribute("SpillLevel");
        var threads = (string?)spill.Attribute("SpilledThreadCount");
        return (level, threads) switch
        {
            (null, null) => string.Empty,
            (_, null) => $" (level {level})",
            (null, _) => $" ({threads} threads)",
            _ => $" (level {level}, {threads} threads)",
        };
    }

    private static string SpillDetails(XElement element)
    {
        var written = (string?)element.Attribute("WritesToTempDb");
        var read = (string?)element.Attribute("ReadsFromTempDb");
        var what = element.Name.LocalName.Replace("SpillDetails", string.Empty, StringComparison.Ordinal);
        return written is null && read is null
            ? $"{what} spilled to tempdb."
            : $"{what} spilled to tempdb: {written ?? "?"} pages written, {read ?? "?"} read.";
    }

    private static string Describe(XElement element)
    {
        var attributes = string.Join(", ", element.Attributes().Select(attribute => $"{attribute.Name.LocalName}={attribute.Value}"));
        return attributes.Length == 0 ? element.Name.LocalName : $"{element.Name.LocalName} ({attributes})";
    }

    private static List<string> ColumnGroup(XElement missingIndex, string usage) =>
        [.. missingIndex.Elements(Ns + "ColumnGroup")
            .Where(group => string.Equals((string?)group.Attribute("Usage"), usage, StringComparison.OrdinalIgnoreCase))
            .Elements(Ns + "Column")
            .Select(column => (string?)column.Attribute("Name"))
            .OfType<string>()];

    // Descendants named <paramref name="localName"/> that are not inside another element that
    // <paramref name="stopAt"/> matches: a RelOp's own child operators, not its grandchildren.
    private static IEnumerable<XElement> ChildrenStoppingAt(XElement parent, string localName, Func<XElement, bool> stopAt)
    {
        foreach (var child in parent.Elements())
        {
            if (child.Name == Ns + localName)
            {
                yield return child;
            }
            else if (!stopAt(child))
            {
                foreach (var nested in ChildrenStoppingAt(child, localName, stopAt))
                {
                    yield return nested;
                }
            }
        }
    }

    private static void Keep(Dictionary<string, string> properties, XElement? element, string attribute, string? key = null)
    {
        if ((string?)element?.Attribute(attribute) is { } value)
        {
            properties[key ?? attribute] = value;
        }
    }

    private static double? Number(XElement? element, string attribute) =>
        (string?)element?.Attribute(attribute) is { } text
        && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    private static string? Unquote(string? name) =>
        name is null ? null : name.Length >= 2 && name[0] == '[' && name[^1] == ']' ? name[1..^1].Replace("]]", "]", StringComparison.Ordinal) : name;
}
