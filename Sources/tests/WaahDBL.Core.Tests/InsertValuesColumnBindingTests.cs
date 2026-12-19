using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 标度刻意取 <b>4</b>（≠ <c>ParameterCollector</c> 对 decimal 的兜底 6），
    /// 用于判别「元数据来自列声明」还是「来自兜底」—— 若取 (18,6) 则两者同值，测不出东西。
    /// 列名也刻意与属性名不同（<c>[Column(Name = …)]</c>），以复现 P13/Bug2 的触发条件。
    /// </summary>
    [Table("t_prec", Schema = "dbo")]
    public class PrecisionProbe
    {
        [Column(IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "amount", Precision = 18, Scale = 4)]
        public decimal Amount { get; set; }

        [Column(Name = "code", Length = 32)]
        public string Code { get; set; }
    }

    /// <summary>
    /// P13 / Bug2 回归：<c>InsertBuilder.Values</c> 必须按<b>位置</b>取 <c>Columns()</c> 记下的列元数据，
    /// 不得拿 <c>ColumnNode.ColumnName</c>（DB 列名）去反查 <c>TableInfo.FindColumn</c>
    /// —— 后者是<b>按属性名严格相等</b>匹配的，列名 ≠ 属性名时恒得 null。
    /// <para>
    /// <b>修复前的两个症状</b>（同一根因）：
    /// <list type="number">
    /// <item>多行 <c>Values(IEnumerable&lt;T&gt;)</c> 解引用 <c>column.Property</c> ⇒
    ///   <c>NullReferenceException</c>（多行插入完全不可用）；</item>
    /// <item>单行 <c>Values(object[])</c>（D194 已删除该重载，现由 <c>Values(T)</c> 走同一条取值路径）
    ///   因 <c>ParameterCollector.Add(value, null)</c>
    ///   文档明写「column 可为 null」而<b>静默走下去</b> ⇒ Length/Precision/Scale 全丢，
    ///   decimal 还会落到 (18,6) 的兜底值（<b>静默降级</b>，正是本项目铁律要禁止的）。</item>
    /// </list>
    /// </para>
    /// <para>
    /// 为什么此前 848 条测试全绿：既有用例用的实体（如 <c>OrderProbe</c>）虽然也带
    /// <c>[Column(Name = …)]</c>，但<b>没有一条断言参数元数据（Size/Precision/Scale）</b>，
    /// 也没有一条对带列名映射的实体做<b>多行</b>插入。真库探针一跑就崩。
    /// </para>
    /// </summary>
    public class InsertValuesColumnBindingTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        // ───────────────── ① 多行插入：修复前抛 NullReferenceException ─────────────────

        [Fact]
        public void 多行插入_列名与属性名不同_渲染多组VALUES()
        {
            using (WaahDBLContext db = CreateContext())
            {
                List<OrderProbe> rows = new List<OrderProbe>();
                for (int i = 0; i < 3; i++)
                {
                    OrderProbe row = new OrderProbe();
                    row.LotNo = "L00" + i;
                    row.Status = "Pending";
                    rows.Add(row);
                }

                string sql = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo, o.Status })
                    .Values(rows)
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"t_order\" (\"lot_no\", \"status\")"
                    + " VALUES (@p0, @p1), (@p2, @p3), (@p4, @p5)",
                    sql);
            }
        }

        [Fact]
        public void 多行插入_逐行取各自属性值_不串行()
        {
            using (WaahDBLContext db = CreateContext())
            {
                OrderProbe a = new OrderProbe();
                a.LotNo = "A";
                a.Status = "S-A";

                OrderProbe b = new OrderProbe();
                b.LotNo = "B";
                b.Status = "S-B";

                List<OrderProbe> rows = new List<OrderProbe>();
                rows.Add(a);
                rows.Add(b);

                RenderedSql rendered = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo, o.Status })
                    .Values(rows)
                    .ToRendered();

                Assert.Equal("A", rendered.Parameters[0].Value);
                Assert.Equal("S-A", rendered.Parameters[1].Value);
                Assert.Equal("B", rendered.Parameters[2].Value);
                Assert.Equal("S-B", rendered.Parameters[3].Value);
            }
        }

        // ───────────────── ② 单行插入：修复前静默丢列元数据 ─────────────────

        [Fact]
        public void 单行插入_字符串长度不丢()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo })
                    .Values(new OrderProbe { LotNo = "L001" })
                    .ToRendered();

                // lot_no 声明 Length = 50；修复前为 null。
                Assert.Equal((int?)50, rendered.Parameters[0].Size);
            }
        }

        [Fact]
        public void 单行插入_小数标度不丢_且不是兜底值()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.InsertInto<PrecisionProbe>()
                    .Columns(p => new { p.Amount, p.Code })
                    .Values(new PrecisionProbe { Amount = 1m, Code = "C1" })
                    .ToRendered();

                // amount 声明 (18,4)：若元数据丢了会落到兜底 (18,6)，故 Scale 是否为 4 就是判别式。
                Assert.Equal((byte?)18, rendered.Parameters[0].Precision);
                Assert.Equal((byte?)4, rendered.Parameters[0].Scale);
                Assert.Equal((int?)32, rendered.Parameters[1].Size);
            }
        }

        [Fact]
        public void 多行插入_小数标度同样不丢()
        {
            using (WaahDBLContext db = CreateContext())
            {
                PrecisionProbe row = new PrecisionProbe();
                row.Amount = 2m;
                row.Code = "C2";

                List<PrecisionProbe> rows = new List<PrecisionProbe>();
                rows.Add(row);

                RenderedSql rendered = db.InsertInto<PrecisionProbe>()
                    .Columns(p => new { p.Amount, p.Code })
                    .Values(rows)
                    .ToRendered();

                Assert.Equal((byte?)18, rendered.Parameters[0].Precision);
                Assert.Equal((byte?)4, rendered.Parameters[0].Scale);
                Assert.Equal((int?)32, rendered.Parameters[1].Size);
            }
        }
    }
}
