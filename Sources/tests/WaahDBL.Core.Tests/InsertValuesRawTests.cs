using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <c>InsertBuilder.ValuesRaw</c>（D197）：列由对象属性给，值可以是<b>表达式</b>。
    /// <para>
    /// 覆盖的正是实体表达不了的那部分：<c>NOW()</c>、序列 / 原生片段、<c>CASE</c>、<c>DEFAULT</c>。
    /// 与 <c>Values(T)</c> 的分工是「CLR 值 vs SQL 表达式」，两者不共存于同一条 INSERT。
    /// </para>
    /// </summary>
    public class InsertValuesRawTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 基本_列取属性名_值翻译成表达式()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.InsertInto<OrderProbe>()
                    .ValuesRaw(() => new
                    {
                        LotNo = "L001",
                        Qty = 12.5m,
                        CreatedAt = Sql.Func.Now(),
                        Status = "Open",
                    })
                    .ToRendered();

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"t_order\" (\"lot_no\", \"qty\", \"created_at\", \"status\")"
                    + " VALUES (@p0, @p1, NOW(), @p2)",
                    rendered.Sql);

                // 表达式格不产生参数；普通值仍然是参数，且带列元数据。
                Assert.Equal(3, rendered.Parameters.Count);
                Assert.Equal("L001", rendered.Parameters[0].Value);
                Assert.Equal((int?)50, rendered.Parameters[0].Size);
                Assert.Equal(12.5m, rendered.Parameters[1].Value);
            }
        }

        [Fact]
        public void 成员初始化器形态_同样可用()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.InsertInto<OrderProbe>()
                    .ValuesRaw(() => new OrderProbe { LotNo = "L002", CreatedAt = Sql.Func.Now() })
                    .ToRendered().Sql;

                Assert.Contains("(\"lot_no\", \"created_at\") VALUES (@p0, NOW())", sql);
            }
        }

        [Fact]
        public void 与Columns互斥_两处列序不允许并存()
        {
            using (WaahDBLContext db = CreateContext())
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(delegate
                {
                    db.InsertInto<OrderProbe>()
                        .Columns(o => new { o.LotNo })
                        .ValuesRaw(() => new { LotNo = "L" });
                });

                Assert.Contains("Columns", ex.Message);
            }
        }

        [Fact]
        public void 与DefaultValues互斥()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.InsertInto<OrderProbe>().DefaultValues().ValuesRaw(() => new { LotNo = "L" });
                });
            }
        }

        [Fact]
        public void 未知属性_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<OrderProbe>().ValuesRaw(() => new { NoSuchColumn = 1 });
                });

                Assert.Contains("NoSuchColumn", ex.Message);
            }
        }

        [Fact]
        public void 自增列_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<OrderProbe>().ValuesRaw(() => new { Id = 5, LotNo = "L" });
                });

                Assert.Contains("自增列", ex.Message);
            }
        }

        [Fact]
        public void 顶层Default_渲染DEFAULT关键字()
        {
            using (WaahDBLContext db = CreateContext())
            {
                string sql = db.InsertInto<OrderProbe>()
                    .ValuesRaw(() => new { LotNo = "L", Status = Sql.Default<string>() })
                    .ToRendered().Sql;

                Assert.Contains("(\"lot_no\", \"status\") VALUES (@p0, DEFAULT)", sql);
            }
        }

        [Fact]
        public void 嵌套Default_构建期抛_它是语句级关键字()
        {
            using (WaahDBLContext db = CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<OrderProbe>()
                        .ValuesRaw(() => new { LotNo = Sql.Func.Coalesce(Sql.Default<string>(), "x") });
                });

                Assert.Equal("DEFAULT", ex.Feature);
                Assert.Contains("顶层", ex.Message);
            }
        }

        [Fact]
        public void 多行_顺序不同按列名对准()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.InsertInto<OrderProbe>()
                    .ValuesRaw(() => new { LotNo = "A", Status = "S-A" })
                    .ValuesRaw(() => new { Status = "S-B", LotNo = "B" })
                    .ToRendered();

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"t_order\" (\"lot_no\", \"status\") VALUES (@p0, @p1), (@p2, @p3)",
                    rendered.Sql);
                Assert.Equal("A", rendered.Parameters[0].Value);
                Assert.Equal("S-A", rendered.Parameters[1].Value);
                Assert.Equal("B", rendered.Parameters[2].Value);
                Assert.Equal("S-B", rendered.Parameters[3].Value);
            }
        }

        [Fact]
        public void ValuesRaw后不能再Columns_列序必须唯一()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.InsertInto<OrderProbe>()
                        .ValuesRaw(() => new { LotNo = "A" })
                        .Columns(o => new { o.LotNo, o.Status });
                });
            }
        }

        [Fact]
        public void Values后不能再Columns_防止列序被改()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.InsertInto<OrderProbe>()
                        .Columns(o => new { o.LotNo })
                        .Values(new OrderProbe { LotNo = "A" })
                        .Columns(o => new { o.Status });
                });
            }
        }

        [Fact]
        public void ValuesRaw后不能再From_值行不能被静默丢弃()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.InsertInto<OrderProbe>()
                        .ValuesRaw(() => new { LotNo = "A" })
                        .From(db.From<OrderProbe>().Select(o => new { o.LotNo }));
                });
            }
        }

        [Fact]
        public void From后不能再ValuesRaw()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.InsertInto<OrderProbe>()
                        .From(db.From<OrderProbe>().Select(o => new { o.LotNo }))
                        .ValuesRaw(() => new { LotNo = "A" });
                });
            }
        }

        [Fact]
        public void ExecuteBulk拒绝ValuesRaw_没有实体()
        {
            using (WaahDBLContext db = CreateContext())
            {
                InvalidOperationException ex = Assert.Throws<InvalidOperationException>(delegate
                {
                    db.InsertInto<OrderProbe>()
                        .ValuesRaw(() => new { LotNo = "A" })
                        .ExecuteBulk(new BulkConfig());
                });

                Assert.Contains("实体", ex.Message);
            }
        }

        [Fact]
        public void 多行_属性集合不一致_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.InsertInto<OrderProbe>()
                        .ValuesRaw(() => new { LotNo = "A", Status = "S" })
                        .ValuesRaw(() => new { LotNo = "B" });
                });
            }
        }
    }
}
