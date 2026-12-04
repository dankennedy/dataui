using AwesomeAssertions;
using DataUi.Core.Plans;

namespace DataUi.Tests;

public sealed class SqlServerPlanParserTests
{
    // An estimated plan: a nested loops join of an index seek and a key lookup (the old
    // "Clustered Index Seek, Lookup=1" form), a missing index hint, a plan-affecting conversion
    // and a parameter; then a second statement in the same batch with a scan, a residual
    // predicate and the newer "Key Lookup" operator name.
    private const string EstimatedBatch = """
        <?xml version="1.0" encoding="utf-16"?>
        <ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan" Version="1.564" Build="16.0.1000.6">
          <BatchSequence>
            <Batch>
              <Statements>
                <StmtSimple StatementText="SELECT o.order_id, o.total FROM dbo.orders o WHERE o.customer_ref = @ref" StatementId="1" StatementCompId="1" StatementType="SELECT" StatementSubTreeCost="0.0123" StatementOptmLevel="FULL" CardinalityEstimationModelVersion="160">
                  <QueryPlan CachedPlanSize="24" CompileTime="1">
                    <Warnings>
                      <PlanAffectingConvert ConvertIssue="Seek Plan" Expression="CONVERT_IMPLICIT(nvarchar(20),[o].[customer_ref],0)=[@ref]" />
                    </Warnings>
                    <MemoryGrantInfo SerialRequiredMemory="0" SerialDesiredMemory="0" GrantedMemory="0" MaxUsedMemory="0" />
                    <MissingIndexes>
                      <MissingIndexGroup Impact="87.5">
                        <MissingIndex Database="[shop]" Schema="[dbo]" Table="[orders]">
                          <ColumnGroup Usage="EQUALITY">
                            <Column Name="[customer_ref]" ColumnId="3" />
                          </ColumnGroup>
                          <ColumnGroup Usage="INEQUALITY">
                            <Column Name="[placed_at]" ColumnId="4" />
                          </ColumnGroup>
                          <ColumnGroup Usage="INCLUDE">
                            <Column Name="[total]" ColumnId="5" />
                          </ColumnGroup>
                        </MissingIndex>
                      </MissingIndexGroup>
                    </MissingIndexes>
                    <RelOp NodeId="0" PhysicalOp="Nested Loops" LogicalOp="Inner Join" EstimateRows="12" EstimateIO="0" EstimateCPU="0.00005" AvgRowSize="23" EstimatedTotalSubtreeCost="0.0123" Parallel="0" EstimateRebinds="0" EstimateRewinds="0" EstimatedExecutionMode="Row">
                      <OutputList />
                      <NestedLoops Optimized="0">
                        <RelOp NodeId="1" PhysicalOp="Index Seek" LogicalOp="Index Seek" EstimateRows="12" EstimateIO="0.003125" EstimateCPU="0.0001702" EstimatedTotalSubtreeCost="0.0032952" Parallel="0" EstimateRebinds="0" EstimateRewinds="0">
                          <OutputList />
                          <IndexScan Ordered="1" ScanDirection="FORWARD" ForcedIndex="0" Storage="RowStore">
                            <DefinedValues />
                            <Object Database="[shop]" Schema="[dbo]" Table="[orders]" Index="[ix_orders_placed]" Alias="[o]" IndexKind="NonClustered" />
                            <SeekPredicates>
                              <SeekPredicateNew>
                                <SeekKeys>
                                  <Prefix ScanType="EQ">
                                    <RangeColumns>
                                      <ColumnReference Database="[shop]" Schema="[dbo]" Table="[orders]" Alias="[o]" Column="placed_at" />
                                    </RangeColumns>
                                    <RangeExpressions>
                                      <ScalarOperator ScalarString="'2026-01-01'" />
                                    </RangeExpressions>
                                  </Prefix>
                                </SeekKeys>
                              </SeekPredicateNew>
                            </SeekPredicates>
                          </IndexScan>
                        </RelOp>
                        <RelOp NodeId="2" PhysicalOp="Clustered Index Seek" LogicalOp="Clustered Index Seek" EstimateRows="1" EstimateIO="0.003125" EstimateCPU="0.0001581" EstimatedTotalSubtreeCost="0.009" Parallel="0" EstimateRebinds="11" EstimateRewinds="0">
                          <OutputList />
                          <IndexScan Lookup="1" Ordered="1" ScanDirection="FORWARD" ForcedIndex="0" Storage="RowStore">
                            <DefinedValues />
                            <Object Database="[shop]" Schema="[dbo]" Table="[orders]" Index="[pk_orders]" Alias="[o]" TableReferenceId="-1" IndexKind="Clustered" />
                          </IndexScan>
                        </RelOp>
                      </NestedLoops>
                    </RelOp>
                    <ParameterList>
                      <ColumnReference Column="@ref" ParameterDataType="nvarchar(20)" ParameterCompiledValue="N'C-100'" />
                    </ParameterList>
                  </QueryPlan>
                </StmtSimple>
                <StmtSimple StatementText="&#xD;&#xA;SELECT c.name FROM dbo.customers c WHERE c.region = 'North'" StatementId="2" StatementType="SELECT" StatementSubTreeCost="0.5">
                  <QueryPlan>
                    <RelOp NodeId="0" PhysicalOp="Nested Loops" LogicalOp="Inner Join" EstimateRows="400" EstimatedTotalSubtreeCost="0.5">
                      <OutputList />
                      <NestedLoops Optimized="0">
                        <RelOp NodeId="1" PhysicalOp="Clustered Index Scan" LogicalOp="Clustered Index Scan" EstimateRows="400" EstimatedTotalSubtreeCost="0.3">
                          <OutputList />
                          <IndexScan Ordered="0" ForcedIndex="0" Storage="RowStore">
                            <DefinedValues />
                            <Object Database="[shop]" Schema="[dbo]" Table="[customers]" Index="[pk_customers]" Alias="[c]" IndexKind="Clustered" />
                            <Predicate>
                              <ScalarOperator ScalarString="[shop].[dbo].[customers].[region] as [c].[region]='North'" />
                            </Predicate>
                          </IndexScan>
                        </RelOp>
                        <RelOp NodeId="2" PhysicalOp="Key Lookup" LogicalOp="Key Lookup" EstimateRows="1" EstimatedTotalSubtreeCost="0.15" EstimateRebinds="399" EstimateRewinds="0">
                          <OutputList />
                          <IndexScan Lookup="1" Ordered="1" ForcedIndex="0" Storage="RowStore">
                            <DefinedValues />
                            <Object Database="[shop]" Schema="[dbo]" Table="[customers]" Index="[pk_customers]" Alias="[c]" IndexKind="Clustered" />
                          </IndexScan>
                        </RelOp>
                      </NestedLoops>
                    </RelOp>
                  </QueryPlan>
                </StmtSimple>
              </Statements>
            </Batch>
          </BatchSequence>
        </ShowPlanXML>
        """;

    // An actual plan (STATISTICS XML) from a parallel query: a sort that spilled, over a scan run
    // on two threads whose counters must be summed.
    private const string ActualPlan = """
        <ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan" Version="1.564" Build="16.0.1000.6">
          <BatchSequence>
            <Batch>
              <Statements>
                <StmtSimple StatementText="SELECT * FROM dbo.order_lines ORDER BY amount" StatementSubTreeCost="12.75" StatementOptmLevel="FULL">
                  <QueryPlan DegreeOfParallelism="2">
                    <MemoryGrantInfo GrantedMemory="1024" MaxUsedMemory="1024" />
                    <QueryTimeStats CpuTime="310" ElapsedTime="245" />
                    <RelOp NodeId="0" PhysicalOp="Sort" LogicalOp="Sort" EstimateRows="1000" EstimatedTotalSubtreeCost="12.75" Parallel="1">
                      <OutputList />
                      <Warnings>
                        <SpillToTempDb SpillLevel="1" SpilledThreadCount="2" />
                        <SortSpillDetails GrantedMemoryKb="1024" UsedMemoryKb="1024" WritesToTempDb="5120" ReadsFromTempDb="5120" />
                      </Warnings>
                      <MemoryFractions Input="1" Output="1" />
                      <RunTimeInformation>
                        <RunTimeCountersPerThread Thread="1" ActualRows="50000" ActualEndOfScans="1" ActualExecutions="1" ActualElapsedms="240" ActualExecutionMode="Row" />
                        <RunTimeCountersPerThread Thread="2" ActualRows="48000" ActualEndOfScans="1" ActualExecutions="1" ActualElapsedms="236" ActualExecutionMode="Row" />
                      </RunTimeInformation>
                      <Sort Distinct="0">
                        <OrderBy />
                        <RelOp NodeId="1" PhysicalOp="Table Scan" LogicalOp="Table Scan" EstimateRows="1000" EstimatedTotalSubtreeCost="2.5" Parallel="1">
                          <OutputList />
                          <RunTimeInformation>
                            <RunTimeCountersPerThread Thread="1" ActualRows="50000" ActualRowsRead="60000" ActualExecutions="1" ActualElapsedms="80" ActualLogicalReads="600" />
                            <RunTimeCountersPerThread Thread="2" ActualRows="48000" ActualRowsRead="58000" ActualExecutions="1" ActualElapsedms="95" ActualLogicalReads="580" />
                          </RunTimeInformation>
                          <TableScan Ordered="0" ForcedIndex="0" Storage="RowStore">
                            <DefinedValues />
                            <Object Database="[shop]" Schema="[dbo]" Table="[order_lines]" IndexKind="Heap" />
                          </TableScan>
                        </RelOp>
                      </Sort>
                    </RelOp>
                    <ParameterList>
                      <ColumnReference Column="@minimum" ParameterCompiledValue="(10)" ParameterRuntimeValue="(5000)" />
                    </ParameterList>
                  </QueryPlan>
                </StmtSimple>
              </Statements>
            </Batch>
          </BatchSequence>
        </ShowPlanXML>
        """;

    [Fact]
    public void An_estimated_batch_gives_one_statement_per_StmtSimple_with_its_operator_tree()
    {
        var plan = SqlServerPlanParser.Parse([EstimatedBatch], PlanMode.Estimated);

        plan.Mode.Should().Be(PlanMode.Estimated);
        plan.Format.Should().Be(PlanFormat.SqlServerXml);
        plan.Raw.Should().Be(EstimatedBatch);
        plan.Statements.Select(statement => statement.Text).Should().Equal(
            "SELECT o.order_id, o.total FROM dbo.orders o WHERE o.customer_ref = @ref",
            "SELECT c.name FROM dbo.customers c WHERE c.region = 'North'");

        var first = plan.Statements[0];
        first.EstimatedCost.Should().Be(0.0123);
        first.TotalCost.Should().Be(0.0123);
        first.Properties.Should().Contain("StatementOptmLevel", "FULL").And.Contain("CardinalityEstimationModelVersion", "160");
        var join = first.Root!;
        (join.Id, join.Operator, join.Detail, join.Access, join.EstimatedRows).Should().Be((0, "Nested Loops", "Inner Join", PlanAccess.None, 12d));
        join.EstimatedExecutions.Should().Be(1);
        join.Properties.Should().Contain("EstimatedExecutionMode", "Row");

        var seek = join.Children[0];
        (seek.Id, seek.Operator, seek.Detail, seek.Access).Should().Be((1, "Index Seek", null, PlanAccess.Seek));
        (seek.Schema, seek.Table, seek.Index).Should().Be(("dbo", "orders", "ix_orders_placed"));
        seek.IndexCondition.Should().Be("o.placed_at = '2026-01-01'");

        var lookup = join.Children[1];
        (lookup.Id, lookup.Operator, lookup.Access, lookup.Index).Should().Be((2, "Clustered Index Seek", PlanAccess.Lookup, "pk_orders"));
        lookup.EstimatedExecutions.Should().Be(12, "rebinds plus rewinds plus one");
    }

    [Fact]
    public void A_scan_keeps_its_residual_predicate_and_Key_Lookup_is_a_lookup()
    {
        var statement = SqlServerPlanParser.Parse([EstimatedBatch], PlanMode.Estimated).Statements[1];

        var scan = statement.Root!.Children[0];
        (scan.Operator, scan.Access, scan.Table).Should().Be(("Clustered Index Scan", PlanAccess.Scan, "customers"));
        scan.Predicate.Should().Be("[shop].[dbo].[customers].[region] as [c].[region]='North'");
        scan.IndexCondition.Should().BeNull();

        var lookup = statement.Root.Children[1];
        (lookup.Operator, lookup.Access, lookup.EstimatedExecutions).Should().Be(("Key Lookup", PlanAccess.Lookup, 400d));
    }

    [Fact]
    public void Own_cost_is_the_subtree_cost_less_the_childrens()
    {
        var root = SqlServerPlanParser.Parse([EstimatedBatch], PlanMode.Estimated).Statements[1].Root!;

        root.OwnCost.Should().BeApproximately(0.05, 1e-9);
        root.Children[0].OwnCost.Should().Be(0.3);
    }

    [Fact]
    public void Conversions_missing_indexes_and_parameters_are_read_from_the_query_plan()
    {
        var statement = SqlServerPlanParser.Parse([EstimatedBatch], PlanMode.Estimated).Statements[0];

        var warning = statement.Warnings.Should().ContainSingle().Subject;
        warning.Kind.Should().Be(PlanWarningKind.ImplicitConversion);
        warning.Message.Should().Contain("CONVERT_IMPLICIT(nvarchar(20),[o].[customer_ref],0)=[@ref]").And.Contain("index seek");

        var index = statement.MissingIndexes.Should().ContainSingle().Subject;
        (index.Schema, index.Table, index.Impact).Should().Be(("dbo", "orders", 87.5));
        index.EqualityColumns.Should().Equal("[customer_ref]");
        index.InequalityColumns.Should().Equal("[placed_at]");
        index.IncludeColumns.Should().Equal("[total]");
        index.CreateStatement.Should().Be(
            "CREATE INDEX IX_orders_customer_ref_placed_at ON dbo.orders ([customer_ref], [placed_at]) INCLUDE ([total]);");

        statement.Parameters.Should().Equal(new PlanParameter("@ref", "N'C-100'", null));
    }

    [Fact]
    public void An_actual_plan_sums_thread_counters_and_reads_spills_and_timings()
    {
        var plan = SqlServerPlanParser.Parse([ActualPlan], PlanMode.Actual);

        plan.Mode.Should().Be(PlanMode.Actual);
        var statement = plan.Statements.Should().ContainSingle().Subject;
        statement.ExecutionTimeMs.Should().Be(245);
        statement.Properties.Should().Contain("ElapsedTimeMs", "245").And.Contain("CpuTimeMs", "310")
            .And.Contain("GrantedMemoryKB", "1024").And.Contain("MaxUsedMemoryKB", "1024");
        statement.Parameters.Should().Equal(new PlanParameter("@minimum", "(10)", "(5000)"));

        var sort = statement.Root!;
        (sort.Operator, sort.ActualRows, sort.ActualExecutions, sort.ActualTimeMs).Should().Be(("Sort", 98000d, 2d, 240d));
        sort.Properties.Should().Contain("Parallel", "1").And.Contain("ActualExecutionMode", "Row");
        sort.Warnings.Select(warning => warning.Kind).Should().Equal(PlanWarningKind.Spill, PlanWarningKind.Spill);
        sort.Warnings[0].Message.Should().Be("Spilled to tempdb (level 1, 2 threads).");
        sort.Warnings[1].Message.Should().Contain("5120 pages written");

        var scan = sort.Children.Should().ContainSingle().Subject;
        (scan.Id, scan.Operator, scan.Access, scan.Table, scan.Index).Should().Be((1, "Table Scan", PlanAccess.Scan, "order_lines", null));
        (scan.ActualRows, scan.ActualTimeMs, scan.RowsRemovedByFilter).Should().Be((98000d, 95d, 20000d));
        scan.Properties.Should().Contain("ActualLogicalReads", "1180");
        plan.Tables.Should().Equal(("dbo", "order_lines"));
    }

    [Fact]
    public void Several_documents_are_kept_in_order_and_joined_raw()
    {
        var plan = SqlServerPlanParser.Parse([EstimatedBatch, ActualPlan], PlanMode.Estimated);

        plan.Statements.Should().HaveCount(3);
        plan.Raw.Should().Be(EstimatedBatch + "\n\n" + ActualPlan);
        plan.Tables.Should().Equal(("dbo", "orders"), ("dbo", "customers"), ("dbo", "order_lines"));
    }

    [Fact]
    public void Statements_without_a_plan_and_unknown_warnings_do_not_break_parsing()
    {
        const string xml = """
            <ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan" Version="1.564">
              <BatchSequence><Batch><Statements>
                <StmtSimple StatementText="SET NOCOUNT ON" StatementType="SET ON/OFF" />
                <StmtSimple StatementText="SELECT a.x FROM dbo.a CROSS JOIN dbo.b" StatementSubTreeCost="1">
                  <QueryPlan>
                    <RelOp NodeId="0" PhysicalOp="Nested Loops" LogicalOp="Inner Join" EstimateRows="10">
                      <Warnings NoJoinPredicate="true">
                        <ColumnsWithNoStatistics>
                          <ColumnReference Schema="[dbo]" Table="[a]" Column="x" />
                        </ColumnsWithNoStatistics>
                        <SomethingNew Value="7" />
                      </Warnings>
                      <NestedLoops Optimized="0" />
                    </RelOp>
                  </QueryPlan>
                </StmtSimple>
              </Statements></Batch></BatchSequence>
            </ShowPlanXML>
            """;

        var plan = SqlServerPlanParser.Parse([xml, " "], PlanMode.Estimated);

        plan.Statements[0].Root.Should().BeNull();
        var root = plan.Statements[1].Root!;
        (root.EstimatedCost, root.EstimatedExecutions).Should().Be((null, null));
        root.Warnings.Select(warning => warning.Kind).Should().Equal(
            PlanWarningKind.NoJoinPredicate, PlanWarningKind.MissingStatistics, PlanWarningKind.Other);
        root.Warnings[1].Message.Should().Be("No statistics on a.x.");
        root.Warnings[2].Message.Should().Be("SomethingNew (Value=7)");
    }
}
