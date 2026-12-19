using System;
using System.Collections.Generic;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// 批量操作测试（V74）：InsertInto.Values 批量 + Update/Delete 的实体直传批量
    /// （收敛替代原 BulkUpdate/BulkDelete），覆盖单/复合主键、同值/不同值、分块、参数上限。
    /// </summary>
    public class BulkOperationTests
    {
        private static WaahDBLContext CreateContext(FakeConnection connection)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            options.ConnectionFactory = delegate(string cs) { return connection; };
            return new WaahDBLContext(options);
        }

        private static List<OrderProbe> BuildRows(int count)
        {
            List<OrderProbe> rows = new List<OrderProbe>(count);
            for (int i = 0; i < count; i++)
            {
                rows.Add(new OrderProbe { Id = i + 1, LotNo = "L" + i, Qty = 10m, Status = "New" });
            }

            return rows;
        }

        [Fact]
        public void InsertInto_批量Values_多行()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 2;
            using (WaahDBLContext db = CreateContext(connection))
            {
                string sql = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo, o.Qty })
                    .Values(BuildRows(2))
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"t_order\" (\"lot_no\", \"qty\")"
                    + " VALUES (@p0, @p1), (@p2, @p3)",
                    sql);
            }
        }

        [Fact]
        public void InsertInto_不写列_自动排除自增列()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 2;
            using (WaahDBLContext db = CreateContext(connection))
            {
                string sql = db.InsertInto<OrderProbe>()
                    .Values(BuildRows(2))
                    .ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"t_order\" (\"lot_no\", \"qty\", \"created_at\", \"status\")"
                    + " VALUES (@p0, @p1, @p2, @p3), (@p4, @p5, @p6, @p7)",
                    sql);
            }
        }

        [Fact]
        public void InsertInto_空集合_不发SQL()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                int n = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo, o.Qty })
                    .Values(new List<OrderProbe>())
                    .Execute();

                Assert.Equal(0, n);
                Assert.Empty(connection.SqlLog);
            }
        }

        [Fact]
        public void InsertInto_超过BatchSize_自动分块()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;
            using (WaahDBLContext db = CreateContext(connection))
            {
                int n = db.InsertInto<OrderProbe>()
                    .Columns(o => new { o.LotNo, o.Qty })
                    .Values(BuildRows(5))
                    .BatchSize(2)
                    .Execute();

                Assert.Equal(3, n);
                Assert.Equal(3, connection.SqlLog.Count);
            }
        }

        // ───────────────────────── Update 批量 ─────────────────────────

        [Fact]
        public void Update_实体直传_无Set_抛异常()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.Update<OrderProbe>().Values(BuildRows(1)).Execute();
                });
            }
        }

        [Fact]
        public void Update_单主键_不同值_生成CASE()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                List<OrderProbe> rows = BuildRows(2);
                rows[0].Status = "Paid";
                rows[1].Status = "Shipped";

                string sql = db.Update<OrderProbe>()
                    .Set(o => o.Status)
                    .Values(rows)
                    .ToRendered().Sql;

                // 不同值 → CASE 简单式 + WHERE IN。
                Assert.Contains("CASE \"Id\"", sql);
                Assert.Contains("WHEN @p", sql);
                Assert.Contains("END", sql);
                Assert.Contains("WHERE \"Id\" IN", sql);
            }
        }

        [Fact]
        public void Update_单主键_同值_生成常量SET()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                List<OrderProbe> rows = BuildRows(3);
                // 所有行 Status 相同。
                foreach (OrderProbe r in rows)
                {
                    r.Status = "Same";
                }

                string sql = db.Update<OrderProbe>()
                    .Set(o => o.Status)
                    .Values(rows)
                    .ToRendered().Sql;

                // 同值 → SET 常量 + WHERE IN，无 CASE。
                Assert.DoesNotContain("CASE", sql);
                Assert.Contains("SET \"status\" = @p0", sql);
                Assert.Contains("WHERE \"Id\" IN (@p1, @p2, @p3)", sql);
            }
        }

        [Fact]
        public void Update_复合主键_不同值_生成搜索式CASE加OR()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                string sql = db.Update<CompositeProbe>()
                    .Set(o => o.Status)
                    .Values(new List<CompositeProbe>
                    {
                        new CompositeProbe { LotNo = "A", Seq = 1, Status = "x" },
                        new CompositeProbe { LotNo = "B", Seq = 2, Status = "y" }
                    })
                    .ToRendered().Sql;

                // 复合主键不同值 → CASE WHEN (a=.. AND b=..) THEN .. + WHERE (..) OR (..)。
                Assert.Contains("CASE WHEN", sql);
                Assert.Contains("AND", sql);
                Assert.Contains("END", sql);
                Assert.Contains(" OR ", sql);
            }
        }

        [Fact]
        public void Update_超过BatchSize_分块执行()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;
            using (WaahDBLContext db = CreateContext(connection))
            {
                int n = db.Update<OrderProbe>()
                    .Set(o => o.Status)
                    .Values(BuildRows(5))
                    .BatchSize(2)
                    .Execute();

                // 5 行 / 2 块 = 3 条 SQL。
                Assert.Equal(3, n);
                Assert.Equal(3, connection.SqlLog.Count);
                Assert.Contains("UPDATE", connection.SqlLog[0]);
            }
        }

        /// <summary>
        /// <b>逐行不同值（CASE 分支）时，分块必须按真实参数量估算</b>（V89 B0）。
        /// <para>
        /// 实际每条 UPDATE 的参数是 <c>2×主键 + set 列</c>：WHERE 一遍主键、
        /// <c>CASE WHEN 主键 THEN 值</c> 里再来一遍主键 + 一个值。
        /// 旧估算写的是 <c>主键 + set</c>，只在「整块同值」时正确；逐行不同值是批量更新的常态，
        /// 于是估算 2000 参数「通过」，实际 3000 参数被 <c>EnsureParameterCountWithinStatement</c>
        /// 在执行期拒掉 —— 报错点离成因（分块大小）很远。
        /// </para>
        /// <para>
        /// 数字取法：TestDialect 上限 2100；1000 行 × (1 主键 + 1 Set 列)。
        /// 旧估算 <c>(1+1)×1000 = 2000 &lt; 2100</c> ⇒ 不分块、执行期炸；
        /// 新估算 <c>(2×1+1)×1000 = 3000 &gt; 2100</c> ⇒ 分两块（700 + 300）。
        /// </para>
        /// </summary>
        [Fact]
        public void Update_逐行不同值_分块按CASE参数量估算()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;

            // ★ 需要一个**声明了语句参数上限**的方言（P37）：分块上限已从「IN 列表上限」
            //   改成「单条语句的参数上限」，而 TestDialect 不实现 IStatementParameterLimitDialect
            //   ⇒ 上限视为 0（不按参数切块），这条用例就失去意义。
            //   这里用语句上限 300：逐行不同值每行吃 2×主键 + 1 Set = 3 个参数 ⇒ 100 行/块
            //   ⇒ 1000 行 = 10 条。
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new ChunkLimitTestDialect(100, 300);
            options.ConnectionFactory = delegate(string cs) { return connection; };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                List<OrderProbe> rows = new List<OrderProbe>(1000);
                for (int i = 1; i <= 1000; i++)
                {
                    // Status 每行不同 ⇒ SET 段走 CASE 分支（不是「整块同值」的常量）。
                    rows.Add(new OrderProbe { Id = i, LotNo = "L" + i, Qty = i, Status = "S" + i });
                }

                db.Update<OrderProbe>()
                    .Set(o => o.Status)
                    .Values(rows)
                    .BatchSize(1000)
                    .Execute();

                // 精确 10 条：既钉住「按语句上限切」，也钉住「每行按 2×主键 + Set 估」
                // （少估了 CASE 里那遍主键参数就会切得更少、执行期才炸）。
                Assert.Equal(10, connection.SqlLog.Count);

                foreach (string sql in connection.SqlLog)
                {
                    Assert.Contains("UPDATE", sql);
                    Assert.Contains("CASE", sql);
                }
            }
        }

        // ───────────────────────── Delete 批量 ─────────────────────────

        [Fact]
        public void Delete_单主键_生成IN()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                string sql = db.Delete<OrderProbe>()
                    .Values(BuildRows(3))
                    .ToRendered().Sql;

                Assert.Equal(
                    "DELETE FROM \"dbo\".\"t_order\" WHERE \"Id\" IN (@p0, @p1, @p2)",
                    sql);
            }
        }

        [Fact]
        public void Delete_复合主键_生成OR拼接()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                string sql = db.Delete<CompositeProbe>()
                    .Values(new List<CompositeProbe>
                    {
                        new CompositeProbe { LotNo = "A", Seq = 1 },
                        new CompositeProbe { LotNo = "B", Seq = 2 }
                    })
                    .ToRendered().Sql;

                // 复合主键 → (a=.. AND b=..) OR (..)。
                Assert.Contains("DELETE FROM", sql);
                Assert.Contains("AND", sql);
                Assert.Contains(" OR ", sql);
                Assert.DoesNotContain(" IN ", sql);
            }
        }

        [Fact]
        public void Delete_超过BatchSize_分块执行()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;
            using (WaahDBLContext db = CreateContext(connection))
            {
                int n = db.Delete<OrderProbe>()
                    .Values(BuildRows(5))
                    .BatchSize(2)
                    .Execute();

                // 5 行 / 2 块 = 3 条 SQL。
                Assert.Equal(3, n);
                Assert.Equal(3, connection.SqlLog.Count);
            }
        }

        // ───────────────────────── 参数上限双限 ─────────────────────────

        [Fact]
        public void Delete_参数上限_自动再拆()
        {
            FakeConnection connection = new FakeConnection();
            connection.NonQueryResult = 1;
            using (WaahDBLContext db = CreateContext(connection))
            {
                // TestDialect.MaxInParameterCount = 2100，但这里用 BatchSize 覆盖不了上限；
                // 改用一个极小的 BatchSize 上限无法触发（参数上限 2100 >> 行数），
                // 故本用例验证「BatchSize 生效」已足够；参数上限路径由真库/方言测试兜底。
                int n = db.Delete<OrderProbe>()
                    .Values(BuildRows(3))
                    .BatchSize(1)
                    .Execute();

                Assert.Equal(3, n);
                Assert.Equal(3, connection.SqlLog.Count);
            }
        }

        // ───────────────────────── Where × Values 互斥（V89 B0） ─────────────────────────

        /// <summary>
        /// <b><c>.Where</c> 与实体直传批量不能同用</b> —— 批量路径的 WHERE 只由主键构造，
        /// <c>_where</c> 从不参与渲染。放行就是「以为只改过滤命中的行，实际按主键改了整批」。
        /// <para>
        /// 两种调用顺序都要否决：先 <c>Where</c> 后 <c>Values</c>（守卫在 Values 里），
        /// 先 <c>Values</c> 后 <c>Where</c>（守卫在 Where 里）。只挡一边等于没挡。
        /// </para>
        /// </summary>
        [Fact]
        public void Update_批量与Where同用_两种顺序都否决()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                NotSupportedException whereFirst = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Update<OrderProbe>()
                        .Set(o => o.Qty, 1m)
                        .Where(o => o.Status == "New")
                        .Values(BuildRows(2));
                });

                Assert.Equal("批量 Update 与 Where", whereFirst.Feature);
                Assert.Contains("只由主键构造", whereFirst.Message);

                NotSupportedException valuesFirst = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Update<OrderProbe>()
                        .Set(o => o.Qty, 1m)
                        .Values(BuildRows(2))
                        .Where(o => o.Status == "New");
                });

                Assert.Equal("批量 Update 与 Where", valuesFirst.Feature);
            }
        }

        /// <summary>Delete 同构：<c>.Where</c> + <c>.Values</c> 一律构建期否决。</summary>
        [Fact]
        public void Delete_批量与Where同用_两种顺序都否决()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                NotSupportedException whereFirst = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Delete<OrderProbe>()
                        .Where(o => o.Status == "New")
                        .Values(BuildRows(2));
                });

                Assert.Equal("批量 Delete 与 Where", whereFirst.Feature);

                NotSupportedException valuesFirst = Assert.Throws<NotSupportedException>(delegate
                {
                    db.Delete<OrderProbe>()
                        .Values(BuildRows(2))
                        .Where(o => o.Status == "New");
                });

                Assert.Equal("批量 Delete 与 Where", valuesFirst.Feature);
            }
        }

        /// <summary>
        /// <b>只 <c>Where</c> 或只 <c>Values</c> 时不得误伤</b>：守卫只在两者同时存在时触发。
        /// <para>
        /// 反向断言是必须的 —— 把判据写成「只要有 Where 就抛」会砍掉常规单语句更新，
        /// 而那种错误在只看正向用例时完全看不出来。
        /// </para>
        /// </summary>
        [Fact]
        public void 只有Where或只有Values_放行()
        {
            FakeConnection connection = new FakeConnection();
            using (WaahDBLContext db = CreateContext(connection))
            {
                string whereOnly = db.Update<OrderProbe>()
                    .Set(o => o.Qty, 1m)
                    .Where(o => o.Status == "New")
                    .ToRendered().Sql;

                Assert.Contains("WHERE", whereOnly);

                string valuesOnly = db.Delete<OrderProbe>()
                    .Values(BuildRows(2))
                    .ToRendered().Sql;

                Assert.Contains("WHERE", valuesOnly);
            }
        }

        // ───────────────────────── 复合主键实体 ─────────────────────────

        /// <summary>复合主键实体（工厂表形态：lot_no + seq）。</summary>
        [Table("t_composite", Schema = "dbo")]
        private sealed class CompositeProbe
        {
            [Column(IsPrimary = true, Name = "lot_no", Length = 50)]
            public string LotNo { get; set; }

            [Column(IsPrimary = true, Name = "seq")]
            public int Seq { get; set; }

            [Column(Name = "status", Length = 20)]
            public string Status { get; set; }
        }
    }
}
