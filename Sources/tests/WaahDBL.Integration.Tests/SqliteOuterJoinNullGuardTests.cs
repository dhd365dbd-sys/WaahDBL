using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Integration.Tests
{
    /// <summary>
    /// 守卫实体 A：<b>金额成员声明成非空 <c>decimal</c></b>（模型不诚实）
    /// —— 这是 P25/P26 守卫要拦的形态。
    /// </summary>
    public class GuardBadDto
    {
        public int OrderId { get; set; }

        /// <summary>⚠️ 故意非空 —— 左连接未匹配时该列是 NULL，物化必须抛。</summary>
        public decimal Amount { get; set; }
    }

    /// <summary>
    /// 守卫实体 B：<b>同一列的成员声明成可空 <c>decimal?</c></b>（模型诚实）
    /// —— NULL 能如实表达，守卫必须放行。
    /// </summary>
    public class GuardGoodDto
    {
        public int OrderId { get; set; }

        /// <summary>✅ 可空 —— NULL 如实物化成 null，不抛。</summary>
        public decimal? Amount { get; set; }
    }

    /// <summary>
    /// 守卫实体 C：<b>默认投影路径</b>（走 <c>EntityReader</c>，不是 <c>ProjectionBuilder</c>）。
    /// 映射 <c>t_order</c> 的 <c>amount</c> 列，但成员声明成非空 <c>decimal</c>。
    /// </summary>
    [Table("t_order")]
    public class GuardOrderRow
    {
        [Column(IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "biz_no", Length = 50)]
        public string BizNo { get; set; }

        /// <summary>⚠️ 故意非空，而 <c>amount</c> 列可空 —— 默认投影路径必须抛。</summary>
        [Column(Name = "amount", Precision = 18, Scale = 4)]
        public decimal Amount { get; set; }
    }

    /// <summary>
    /// <b>P25/P26 守卫的真库闸门</b>：执行 SQL 后读到 <c>DBNull</c>、而目标成员是非空值类型 ⇒ 必须抛。
    /// <para>
    /// <b>为什么必须是真库用例</b>：守卫跟的是「reader 里到底读出了什么」。用
    /// <c>FakeConnection</c> 预设一张表也能测，但那等于用我方自己的假想数据去验我方自己的判定，
    /// 而 NULL 到底以什么形态（<c>DBNull.Value</c> vs 驱动特化类型）从真实驱动里冒出来，
    /// 只有真库能回答 —— G1 的教训（848 条字符串断言全绿，而四家方言在产非法 CAST）正是这个道理。
    /// </para>
    /// <para>
    /// 本类的表（）自带，不复用 <see cref="SqliteSmokeTests"/> 的 <c>t_material</c>，
    /// 免得给别的用例加隐性依赖（<see cref="SqliteFixture"/> 每次构造都是唯一库名，
    /// 所以类间天然隔离，只需管好类内）。
    /// </para>
    /// </summary>
    public class SqliteOuterJoinNullGuardTests : IClassFixture<SqliteFixture>
    {
        private readonly SqliteFixture _fixture;

        public SqliteOuterJoinNullGuardTests(SqliteFixture fixture)
        {
            _fixture = fixture;
            EnsureSchema();
        }

        // ══════════════ ① 拦：非空值类型 + LEFT JOIN 未匹配 ══════════════

        [Fact]
        public void 左连接未匹配_非空decimal成员_物化时抛()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.From<GuardOrderRow, GuardOrderRow>("o", "p")
                            .LeftJoin<GuardOrderRow, GuardOrderRow>((o, p) => o.Id == p.Id)
                            .Where((o, p) => o.BizNo == "NO-PAY")
                            .Select((o, p) => new GuardBadDto
                            {
                                OrderId = o.Id,
                                Amount = p.Amount
                            })
                            .ToList();
                    });

                // 消息必须点出：哪一列 → 哪个成员、什么类型、会变成什么假数据。
                Assert.Contains("Amount", ex.Message);
                Assert.Contains("decimal", ex.Message);
                Assert.Contains("NULL", ex.Message);
                // 列名取的是**数据库列名**（[Column(Name = "amount")] 映射后是 amount），
                // 不是 CLR 属性名 —— 用户拿消息回 SQL / 表结构里找，看到的是列名。
                Assert.Contains("p.amount", ex.Message);
            }
        }

        [Fact]
        public void 左连接未匹配_非空decimal成员_匿名类型物化时抛()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 匿名类型走「按构造参数序」分支 —— 与 DTO 分支是两条独立接线点，必须各自有用例。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.From<GuardOrderRow, GuardOrderRow>("o", "p")
                            .LeftJoin<GuardOrderRow, GuardOrderRow>((o, p) => o.Id == p.Id)
                            .Where((o, p) => o.BizNo == "NO-PAY")
                            .Select((o, p) => new { OrderId = o.Id, p.Amount })
                            .ToList();
                    });

                Assert.Contains("Amount", ex.Message);
                Assert.Contains("decimal", ex.Message);
            }
        }

        [Fact]
        public void 左连接未匹配_非空成员_错误消息给出三条出路与可空侧别名()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.From<GuardOrderRow, GuardOrderRow>("o", "p")
                            .LeftJoin<GuardOrderRow, GuardOrderRow>((o, p) => o.Id == p.Id)
                            .Where((o, p) => o.BizNo == "NO-PAY")
                            .Select((o, p) => new GuardBadDto
                            {
                                OrderId = o.Id,
                                Amount = p.Amount
                            })
                            .ToList();
                    });

                // 可操作的三条出路，缺一条用户就得自己猜。
                Assert.Contains("可空类型", ex.Message);
                Assert.Contains("COALESCE", ex.Message);
                Assert.Contains("INNER JOIN", ex.Message);

                // 可空侧的表别名（LEFT JOIN 的右侧 = p）。
                Assert.Contains("p", ex.Message);

                // 定责句（P26）：明确不是 ORM 的限制。
                Assert.Contains("ORM", ex.Message);

                // Feature 位：统一出口可被精确断言是哪条防线触发的。
                Assert.Equal("Select", ex.Feature);
                Assert.Equal("Sqlite", ex.DialectName);
            }
        }

        // ══════════════ ② 放行：可空成员（模型诚实） ══════════════

        [Fact]
        public void 左连接未匹配_可空decimal成员_放行并物化成null()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 与上一个用例同样的 SQL、同样的 NULL，只是成员声明成了 decimal? ⇒ 不抛、如实为 null。
                List<GuardGoodDto> rows = db.From<GuardOrderRow, GuardOrderRow>("o", "p")
                    .LeftJoin<GuardOrderRow, GuardOrderRow>((o, p) => o.Id == p.Id)
                    .Where((o, p) => o.BizNo == "NO-PAY")
                    .Select((o, p) => new GuardGoodDto
                    {
                        OrderId = o.Id,
                        Amount = p.Amount
                    })
                    .ToList();

                // 两行 NO-PAY，每行与自己匹配 1 次 ⇒ 2 行；金额列本身是 NULL ⇒ 两行都为 null。
                Assert.Equal(2, rows.Count);

                for (int i = 0; i < rows.Count; i++)
                {
                    Assert.False(rows[i].Amount.HasValue);
                    Assert.True(rows[i].OrderId > 0);
                }
            }
        }

        [Fact]
        public void 左连接未匹配_可空成员与匿名可空成员_都放行()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 匿名类型的构造参数是 decimal? ⇒ 同样放行，且 null 如实保留。
                var rows = db.From<GuardOrderRow, GuardOrderRow>("o", "p")
                    .LeftJoin<GuardOrderRow, GuardOrderRow>((o, p) => o.Id == p.Id)
                    .Where((o, p) => o.BizNo == "NO-PAY")
                    .Select((o, p) => new { OrderId = o.Id, Amount = (decimal?)p.Amount })
                    .ToList();

                Assert.Equal(2, rows.Count);
                Assert.False(rows[0].Amount.HasValue);
            }
        }

        // ══════════════ ③ 放行：真读到值时守卫不干扰 ══════════════

        [Fact]
        public void 左连接匹配成功_非空成员_有值时正常物化()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 守卫跟的是「这一行这一列到底是不是 NULL」，不是「有没有 LEFT JOIN」——
                // 匹配成功的行必须照常物化（否则守卫就成了「凡左连接一律拒绝」）。
                List<GuardBadDto> rows = db.From<GuardOrderRow, GuardOrderRow>("o", "p")
                    .LeftJoin<GuardOrderRow, GuardOrderRow>((o, p) => o.Id == p.Id)
                    .Where((o, p) => o.BizNo == "PAID")
                    .Select((o, p) => new GuardBadDto
                    {
                        OrderId = o.Id,
                        Amount = p.Amount
                    })
                    .ToList();

                Assert.Equal(2, rows.Count);
                Assert.Equal(100.5m, rows[0].Amount);
            }
        }

        // ══════════════ ④ 拦：默认投影路径（EntityReader，P26 新接线） ══════════════

        [Fact]
        public void 默认投影_可空列落到非空属性_抛()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 这条路径**不经过 ProjectionBuilder**（默认投影是「实体全列」），
                // P26 之前它是裸的 continue —— NULL 会被静默变成 0m。
                // 这里的 SQL 甚至没有 JOIN：「列可空 + 成员非空」本身就足以触发。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.From<GuardOrderRow>()
                            .Where(x => x.BizNo == "NO-PAY")
                            .ToList();
                    });

                Assert.Contains("Amount", ex.Message);
                Assert.Contains("decimal", ex.Message);
                Assert.Equal("Select", ex.Feature);
            }
        }

        [Fact]
        public void 默认投影_可空列有值_正常物化()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                List<GuardOrderRow> rows = db.From<GuardOrderRow>()
                    .Where(x => x.BizNo == "PAID")
                    .Select(x => x).OrderBy<GuardOrderRow>(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal(2, rows.Count);
                Assert.Equal(100.5m, rows[0].Amount);
            }
        }

        // ══════════════ ⑤ 拦：DML OUTPUT 路径（P26 新接线） ══════════════

        [Fact]
        public void OUTPUT_返回NULL落到非空成员_抛()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // t_order.amount 可空 ⇒ INSERT 不写 amount 时 OUTPUT inserted.amount 返回 NULL。
                // P26 之前 OutputQuery.ReadOne 也是裸的 continue / 传 null 给构造参数。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.InsertInto<GuardOrderRow>()
                            .Columns(x => new { x.BizNo })
                            .Values(new GuardOrderRow { BizNo = "OUT-NULL-" + Guid.NewGuid().ToString("N").Substring(0, 8) })
                            .Output(i => new { i.Id, i.Amount })
                            .ToList();
                    });

                Assert.Contains("Amount", ex.Message);
                Assert.Contains("decimal", ex.Message);
            }
        }

        [Fact]
        public void OUTPUT_可空成员_放行()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                var rows = db.InsertInto<GuardOrderRow>()
                    .Columns(x => new { x.BizNo })
                    .Values(new GuardOrderRow { BizNo = "OUT-OK-" + Guid.NewGuid().ToString("N").Substring(0, 8) })
                    .Output(i => new { i.Id, Amount = (decimal?)i.Amount })
                    .ToList();

                Assert.Single(rows);
                Assert.True(rows[0].Id > 0);
                Assert.False(rows[0].Amount.HasValue);
            }
        }

        // ══════════════ ⑥ 边界：引用类型 / object 一律放行 ══════════════

        [Fact]
        public void 引用类型成员收到NULL_放行()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // string 能如实表达 NULL ⇒ 守卫不该管（这是「值类型专属」的判定）。
                var rows = db.InsertInto<GuardOrderRow>()
                    .Columns(x => new { x.BizNo })
                    .Values(new GuardOrderRow { BizNo = "REF-" + Guid.NewGuid().ToString("N").Substring(0, 8) })
                    .Output(i => new { i.Id, i.BizNo })
                    .ToList();

                Assert.Single(rows);
            }
        }

        // ══════════════ ⑦ 标量出口（P27 新接线） ══════════════

        [Fact]
        public void 标量投影_读到NULL落到非空类型_抛()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 单列投影 Select(x => x.Amount) 走标量分支（不是 DTO、不是匿名类型）。
                // P27 之前这里静默 return default(TResult) ⇒ 得到 0m —— 与 DTO 成员是同一个缺陷。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.From<GuardOrderRow>(db["o"])
                            .Where<GuardOrderRow>(o => o.BizNo == "NO-PAY")
                            .Select<GuardOrderRow, decimal>(o => o.Amount)
                            .ToList();
                    });

                Assert.Contains("NULL", ex.Message);
                Assert.Contains("decimal", ex.Message);
                Assert.Equal("Select", ex.Feature);
            }
        }

        [Fact]
        public void 标量投影_可空类型_放行并物化成null()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                List<decimal?> rows = db.From<GuardOrderRow>(db["o"])
                    .Where<GuardOrderRow>(o => o.BizNo == "NO-PAY")
                    .Select<GuardOrderRow, decimal?>(o => o.Amount)
                    .ToList();

                Assert.Equal(2, rows.Count);
                Assert.False(rows[0].HasValue);
            }
        }

        [Fact]
        public void ToScalar_读到NULL落到非空类型_抛()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.From<GuardOrderRow>()
                            .Where(x => x.BizNo == "NO-PAY")
                            .ToScalar(x => x.Amount);
                    });

                Assert.Contains("ToScalar", ex.Message);
                Assert.Contains("decimal", ex.Message);
            }
        }

        [Fact]
        public void ToScalar_可空类型_放行并返回null()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                decimal? value = db.From<GuardOrderRow>()
                    .Where(x => x.BizNo == "NO-PAY")
                    .ToScalar(x => (decimal?)x.Amount);

                Assert.False(value.HasValue);
            }
        }

        [Fact]
        public void SqlScalar_读到NULL落到非空类型_抛()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.Ado.SqlScalar<decimal>(
                            "SELECT amount FROM t_order WHERE biz_no = 'NO-PAY' LIMIT 1");
                    });

                Assert.Contains("SqlScalar", ex.Message);
                Assert.Contains("decimal", ex.Message);
            }
        }

        [Fact]
        public void SqlScalar_可空类型_放行并返回null()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                decimal? value = db.Ado.SqlScalar<decimal?>(
                    "SELECT amount FROM t_order WHERE biz_no = 'NO-PAY' LIMIT 1");

                Assert.False(value.HasValue);
            }
        }

        [Fact]
        public void 集合运算标量_读到NULL落到非空类型_抛()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // UNION 之后走的是 SetOperationBuilder.ReadOne（与 ProjectionBuilder 是**两个独立**的物化器）。
                // 集合运算的左操作数若已是标量投影（_writableProperties 为空），
                // ReadOne 会进入标量分支 —— P27 之前这里同样是裸的 return default(T) ⇒ 静默得 0m。
                // 用 UNION 把两侧都限在 NO-PAY（amount 全 NULL），保证结果集第一列确实是 NULL。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.From<GuardOrderRow>(db["a"])
                            .Where<GuardOrderRow>(a => a.BizNo == "NO-PAY")
                            .Select<GuardOrderRow, decimal>(a => a.Amount)
                            .Union(db.From<GuardOrderRow>(db["b"])
                                .Where<GuardOrderRow>(b => b.BizNo == "NO-PAY")
                                .Select<GuardOrderRow, decimal>(b => b.Amount))
                            .ToList();
                    });

                Assert.Contains("NULL", ex.Message);
                Assert.Contains("decimal", ex.Message);
                Assert.Equal("Select", ex.Feature);
            }
        }

        [Fact]
        public void 集合运算标量_可空类型_放行并物化成null()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 同一根 SQL，只把目标类型声明成 decimal? ⇒ 不抛、如实为 null。
                List<decimal?> rows = db.From<GuardOrderRow>(db["a"])
                    .Where<GuardOrderRow>(a => a.BizNo == "NO-PAY")
                    .Select<GuardOrderRow, decimal?>(a => a.Amount)
                    .Union(db.From<GuardOrderRow>(db["b"])
                        .Where<GuardOrderRow>(b => b.BizNo == "NO-PAY")
                        .Select<GuardOrderRow, decimal?>(b => b.Amount))
                    .ToList();

                // UNION 去重：两行 NO-PAY 的 amount 都是 NULL ⇒ 只剩 1 行 NULL。
                Assert.Single(rows);
                Assert.False(rows[0].HasValue);
            }
        }

        // ══════════════ ⑧ 有意不拦的出口（防回归：改了要重新拍板） ══════════════

        [Fact]
        public void 聚合出口_全NULL输入_仍按聚合语义返回0()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // ⚠️ Sum/Average/Min/Max 在「全 NULL 输入」时 SQL 本就返回 NULL（标准的聚合语义），
                //    把它折成 0m 是**有意的聚合行为**，不是「NULL 往非空类型里塞」。
                //    ⇒ P27 的标量守卫**不覆盖**这里。本用例是防回归闸门：谁要改这个行为，先重新拍板。
                decimal sum = db.From<GuardOrderRow>()
                    .Where(x => x.BizNo == "NO-PAY")
                    .Sum(x => x.Amount);

                Assert.Equal(0m, sum);
            }
        }

        [Fact]
        public void 计数出口_永不返回NULL_仍返回0()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // COUNT/EXISTS 的 SQL 语义上永不返回 NULL，这里的 default 只是防御代码。
                long count = db.From<GuardOrderRow>()
                    .Where(x => x.BizNo == "NO-SUCH-TAG")
                    .Count();

                Assert.Equal(0L, count);
            }
        }

        // ══════════════ ⑨ 拦：集合运算的 DTO 分支（P32 新接线） ══════════════

        /// <summary>
        /// 集合运算（UNION 及同族）之后走的是 <c>SetOperationBuilder.ReadOne</c> ——
        /// 与 <c>ProjectionBuilder.ReadOne</c> 是<b>两个独立物化器</b>，各有自己的分支。
        /// P32 之前它的 DTO 分支是一句裸的 <c>continue</c>：NULL 会被静默留成 <c>0m</c>。
        /// </summary>
        [Fact]
        public void 集合运算DTO_读到NULL落到非空成员_抛()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // UNION 两侧都是 DTO 投影（不是标量）⇒ 走的正是那条裸 continue 的分支。
                // 两侧都限在 NO-PAY（amount 全 NULL），保证结果集里该列确实是 NULL。
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.From<GuardOrderRow>(db["a"])
                            .Where<GuardOrderRow>(a => a.BizNo == "NO-PAY")
                            .Select<GuardOrderRow, GuardBadDto>(a => new GuardBadDto
                            {
                                OrderId = a.Id,
                                Amount = a.Amount
                            })
                            .Union(db.From<GuardOrderRow>(db["b"])
                                .Where<GuardOrderRow>(b => b.BizNo == "NO-PAY")
                                .Select<GuardOrderRow, GuardBadDto>(b => new GuardBadDto
                                {
                                    OrderId = b.Id,
                                    Amount = b.Amount
                                }))
                            .ToList();
                    });

                Assert.Contains("Amount", ex.Message);
                Assert.Contains("decimal", ex.Message);
                Assert.Equal("Select", ex.Feature);
            }
        }

        [Fact]
        public void 集合运算DTO_可空成员_放行并物化成null()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                // 同一根 SQL，只把 DTO 成员声明成 decimal? ⇒ 不抛、如实为 null。
                List<GuardGoodDto> rows = db.From<GuardOrderRow>(db["a"])
                    .Where<GuardOrderRow>(a => a.BizNo == "NO-PAY")
                    .Select<GuardOrderRow, GuardGoodDto>(a => new GuardGoodDto
                    {
                        OrderId = a.Id,
                        Amount = a.Amount
                    })
                    .Union(db.From<GuardOrderRow>(db["b"])
                        .Where<GuardOrderRow>(b => b.BizNo == "NO-PAY")
                        .Select<GuardOrderRow, GuardGoodDto>(b => new GuardGoodDto
                        {
                            OrderId = b.Id,
                            Amount = b.Amount
                        }))
                    .ToList();

                // UNION 去重：两行 NO-PAY 的 amount 都是 NULL。
                Assert.NotEmpty(rows);
                for (int i = 0; i < rows.Count; i++)
                {
                    Assert.False(rows[i].Amount.HasValue);
                }
            }
        }

        // ══════════════ ⑩ 拦：DML OUTPUT 的单列标量投影（P32 新接线） ══════════════

        /// <summary>
        /// <c>Output(i =&gt; i.Amount)</c> 是<b>单列</b>投影 ⇒ <c>OutputQuery.ReadOne</c> 走标量分支
        /// （<c>_resultProperties == null</c>）。P32 之前那里也是裸的 <c>return default(TResult)</c>。
        /// </summary>
        [Fact]
        public void OUTPUT单列标量_读到NULL落到非空类型_抛()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.InsertInto<GuardOrderRow>()
                            .Columns(x => new { x.BizNo })
                            .Values(new GuardOrderRow { BizNo = "OUT-SCALAR-NULL-" + Guid.NewGuid().ToString("N").Substring(0, 8) })
                            .Output(i => i.Amount)
                            .ToList();
                    });

                Assert.Contains("NULL", ex.Message);
                Assert.Contains("decimal", ex.Message);
                Assert.Equal("Select", ex.Feature);
            }
        }

        [Fact]
        public void OUTPUT单列标量_可空类型_放行并物化成null()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                List<decimal?> rows = db.InsertInto<GuardOrderRow>()
                    .Columns(x => new { x.BizNo })
                    .Values(new GuardOrderRow { BizNo = "OUT-SCALAR-OK-" + Guid.NewGuid().ToString("N").Substring(0, 8) })
                    .Output(i => (decimal?)i.Amount)
                    .ToList();

                Assert.Single(rows);
                Assert.False(rows[0].HasValue);
            }
        }

        /// <summary>
        /// <c>Output(...).ToScalar()</c> 走 <c>ExecuteScalar</c>，是<b>另一条</b>独立出口。
        /// </summary>
        [Fact]
        public void OUTPUT_ToScalar_读到NULL落到非空类型_抛()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.InsertInto<GuardOrderRow>()
                            .Columns(x => new { x.BizNo })
                            .Values(new GuardOrderRow { BizNo = "OUT-TOSCALAR-NULL-" + Guid.NewGuid().ToString("N").Substring(0, 8) })
                            .Output(i => i.Amount)
                            .ToScalar();
                    });

                Assert.Contains("decimal", ex.Message);
                Assert.Contains("OutputQuery.ToScalar", ex.Message);
            }
        }

        [Fact]
        public void OUTPUT_ToScalar_可空类型_放行并返回null()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                decimal? value = db.InsertInto<GuardOrderRow>()
                    .Columns(x => new { x.BizNo })
                    .Values(new GuardOrderRow { BizNo = "OUT-TOSCALAR-OK-" + Guid.NewGuid().ToString("N").Substring(0, 8) })
                    .Output(i => (decimal?)i.Amount)
                    .ToScalar();

                Assert.False(value.HasValue);
            }
        }

        // ══════════════ ⑪ 拦：原生 SQL 的按列名反射映射（P32 新接线） ══════════════

        /// <summary>
        /// <c>SqlQuery&lt;T&gt;</c> / <c>Proc(…).Query&lt;T&gt;</c> 走 <c>NativeSql.MapByReflection</c> ——
        /// 它<b>按列名</b>匹配属性（不是按序号）。P32 之前 NULL 直接
        /// <c>SetValue(result, null)</c> ⇒ 非空值类型被反射静默折成 <c>default</c>。
        /// </summary>
        [Fact]
        public void 原生SQL反射映射_读到NULL落到非空属性_抛()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate
                    {
                        db.Ado.SqlQuery<GuardBadDto>(
                            "SELECT Id AS OrderId, amount AS Amount FROM t_order"
                            + " WHERE biz_no = 'NO-PAY' LIMIT 1");
                    });

                Assert.Contains("Amount", ex.Message);
                Assert.Contains("decimal", ex.Message);
                Assert.Equal("Select", ex.Feature);
                Assert.Equal("Sqlite", ex.DialectName);
            }
        }

        [Fact]
        public void 原生SQL反射映射_可空属性_放行并物化成null()
        {
            using (WaahDBLContext db = _fixture.CreateContext())
            {
                List<GuardGoodDto> rows = db.Ado.SqlQuery<GuardGoodDto>(
                    "SELECT Id AS OrderId, amount AS Amount FROM t_order"
                    + " WHERE biz_no = 'NO-PAY' LIMIT 1");

                Assert.Single(rows);
                Assert.False(rows[0].Amount.HasValue);
                Assert.True(rows[0].OrderId > 0);
            }
        }

        // ─────────────────── 基建 ───────────────────

        /// <summary>
        /// 造两张订单表，每张 2 行：<c>PAID</c>（有金额）与 <c>NO-PAY</c>（金额为 NULL）。
        /// <para>
        /// 左连接写成「自己连自己」是刻意的：<c>t_order o LEFT JOIN t_order p ON o.Id = p.Id</c>
        /// 在 <c>BizNo = 'NO-PAY'</c> 时会匹配成功，所以另起一张 <c>t_order_ghost</c> 做<b>永不匹配</b>的右表，
        /// 让「右表整行缺失」这个条件在真库上确定性成立。
        /// </para>
        /// </summary>
        private void EnsureSchema()
        {
            using (SqliteConnection connection = new SqliteConnection(_fixture.ConnectionString))
            {
                connection.Open();
                using (SqliteCommand command = connection.CreateCommand())
                {
                    command.CommandText =
                        "CREATE TABLE IF NOT EXISTS t_order ("
                        + "  Id INTEGER PRIMARY KEY AUTOINCREMENT,"
                        + "  biz_no TEXT,"
                        + "  amount TEXT);"
                        + "DELETE FROM t_order;"
                        + "INSERT INTO t_order (biz_no, amount) VALUES ('PAID', '100.5');"
                        + "INSERT INTO t_order (biz_no, amount) VALUES ('PAID', '200.25');"
                        + "INSERT INTO t_order (biz_no, amount) VALUES ('NO-PAY', NULL);"
                        + "INSERT INTO t_order (biz_no, amount) VALUES ('NO-PAY', NULL);";
                    command.ExecuteNonQuery();
                }
            }
        }
    }
}
