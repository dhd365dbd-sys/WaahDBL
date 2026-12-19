using System;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>CTE 定义区测试用的源表探针。</summary>
    [Table("t_cte_order", Schema = "dbo")]
    public class CteSetOrderProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "status", Length = 20)]
        public string Status { get; set; }

        [Column(Name = "amount", Precision = 18, Scale = 6)]
        public decimal Amount { get; set; }
    }

    /// <summary>CTE 定义区测试用的写入目标表探针。</summary>
    [Table("t_cte_target", Schema = "dbo")]
    public class CteInsertTargetProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "status", Length = 20)]
        public string Status { get; set; }
    }

    /// <summary>CTE 引用行类型：属性名 = CTE 投影列名（无表特性，纯投影）。</summary>
    public class CteRowProbe
    {
        public int Id { get; set; }
        public string Status { get; set; }
    }

    /// <summary>
    /// 多表 DML 的**物理**关联表探针（V32 尾巴）：多表 UPDATE/DELETE 至少需要
    /// 一个跨表关联谓词，故除目标表外还得有一张能连上的物理表。
    /// </summary>
    [Table("t_cte_material", Schema = "dbo")]
    public class CteJoinProbe
    {
        [Column(IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "order_id")]
        public int OrderId { get; set; }

        [Column(Name = "qty")]
        public int Qty { get; set; }
    }

    /// <summary>
    /// 多 CTE 定义区 + WITH 提升（V29 表位统一；P3 已整体改写为新写法）。
    /// <para>
    /// 本文件验证两件事：
    /// <list type="number">
    /// <item>定义区自身的契约：声明顺序、重名、引用名校验；</item>
    /// <item><b>hoisting 铁律</b>：一条语句的 WITH 列表有且只有一处载体（顶层语句节点），
    ///   源自带的定义必须被提升并清空 —— 否则会渲染出嵌套 WITH。</item>
    /// </list>
    /// </para>
    /// <para>
    /// ⚠️ 旧 API 时代的三条用例已在 P3 退役：
    /// 「空集合 Build 抛」—— 新 API 下空定义区<b>不再是错误</b>（<c>db.Ctes()</c> 返回空集合），
    /// 错误面移到「引用未定义的名字」，由 <c>定义区_引用不存在的名字_渲染前抛</c> 覆盖；
    /// 「Build 之后再 With 抛」—— <b>不可达</b>（新 API 没有可变 builder，越界状态在语法层面写不出来）；
    /// 「Insert 不显式 With 也自动提升」—— 与 <c>Insert_定义随源表位带入_落语句首</c> 重复。
    /// </para>
    /// </summary>
    public class CteDmlTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        /// <summary>统计子串出现次数（用于断言 WITH 只出现一次 —— 嵌套会变成两次）。</summary>
        private static int CountOccurrences(string text, string token)
        {
            int count = 0;
            int index = 0;
            while ((index = text.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += token.Length;
            }

            return count;
        }

        // ───────────────────────── 定义区契约 ─────────────────────────

        [Fact]
        public void 定义区_按声明顺序渲染()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 书写顺序即渲染顺序（V29）：声明时 a 在前，WITH 里 a 也在前。
                CteSet<CteRowProbe, CteRowProbe> ctes = db.Ctes<CteRowProbe, CteRowProbe>("a", "b");

                ctes["a"].Body = db.From<CteSetOrderProbe>(db["o"])
                    .Where<CteSetOrderProbe>(o => o.Status == "OPEN")
                    .Select<CteSetOrderProbe, CteRowProbe>(o => new CteRowProbe
                    {
                        Id = o.Id,
                        Status = o.Status
                    });

                ctes["b"].Body = db.From<CteSetOrderProbe>(db["o"])
                    .Where<CteSetOrderProbe>(o => o.Amount > 100m)
                    .Select<CteSetOrderProbe, CteRowProbe>(o => new CteRowProbe
                    {
                        Id = o.Id,
                        Status = o.Status
                    });

                Assert.Equal(2, ctes.Count);

                string sql = db.From<CteRowProbe>(ctes["a", "x"]).ToRendered().Sql;

                Assert.StartsWith("WITH \"a\" AS (", sql);
                Assert.True(
                    sql.IndexOf("\"a\" AS (", StringComparison.Ordinal)
                        < sql.IndexOf("\"b\" AS (", StringComparison.Ordinal),
                    "定义体应按声明顺序渲染：a 在前、b 在后。实际：" + sql);
                Assert.Contains("FROM \"a\" AS \"x\"", sql);
            }
        }

        [Fact]
        public void 定义区_同名异体定义_抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 同名（同一集合里装两次锚点）→ 构建期抛（V32：不静默覆盖，取哪一个都是错的）。
                CteSet<CteRowProbe> ctes = db.Ctes<CteRowProbe>("a");
                ctes["a"].Body = db.From<CteSetOrderProbe>(db["o"])
                    .Select<CteSetOrderProbe, CteRowProbe>(o => new CteRowProbe
                    {
                        Id = o.Id,
                        Status = o.Status
                    });

                Assert.Throws<NotSupportedException>(delegate
                {
                    ctes["a"].Body = db.From<CteSetOrderProbe>(db["o"])
                        .Select<CteSetOrderProbe, CteRowProbe>(o => new CteRowProbe
                        {
                            Id = o.Id,
                            Status = o.Status + "!"
                        });
                });
            }
        }

        [Fact]
        public void 定义区_定义体引用先定义者_依赖先行并入且在WITH里只出现一次()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<CteRowProbe, CteRowProbe> ctes = db.Ctes<CteRowProbe, CteRowProbe>("a", "b");

                ctes["a"].Body = db.From<CteSetOrderProbe>(db["o"])
                    .Select<CteSetOrderProbe, CteRowProbe>(o => new CteRowProbe
                    {
                        Id = o.Id,
                        Status = o.Status
                    });

                // b 的定义体引用 a：这里用**同集合**的表位 ctes["a", "x"]。
                // 带定义区的表位会把 a 的定义挂进 b 的定义体内部，但组装定义区时会
                // 「依赖先行并入 + 清空本体」把它提到语句级 WITH，本体那份被清掉。
                ctes["b"].Body = db.From<CteRowProbe>(ctes["a", "x"])
                    .Select<CteRowProbe, CteRowProbe>(r => new CteRowProbe
                    {
                        Id = r.Id,
                        Status = r.Status
                    });

                Assert.Equal(2, ctes.Count);     // a 被搬出来一份 + 显式一份 → 按名去重 → 2

                string sql = db.From<CteRowProbe>(ctes["b", "y"]).ToRendered().Sql;

                Assert.StartsWith("WITH \"a\" AS (", sql);
                Assert.Equal(1, CountOccurrences(sql, "\"a\" AS ("));   // 幂等并入，只有一份
                Assert.Equal(1, CountOccurrences(sql, "\"b\" AS ("));
                Assert.Equal(1, CountOccurrences(sql, "WITH "));        // ★ 不得渲染出嵌套 WITH
                Assert.True(
                    sql.IndexOf("\"a\" AS (", StringComparison.Ordinal)
                        < sql.IndexOf("\"b\" AS (", StringComparison.Ordinal),
                    "被依赖者（a）必须排在使用者（b）之前。实际：" + sql);
            }
        }

        [Fact]
        public void 定义区_前向引用_构建期抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 顺序写反：声明成 (b, a)，而 b 的定义体引用了 a。
                CteSet<CteRowProbe, CteRowProbe> ctes = db.Ctes<CteRowProbe, CteRowProbe>("b", "a");

                ctes["b"].Body = db.From<CteRowProbe>(ctes["a", "x"])
                    .Select<CteRowProbe, CteRowProbe>(r => new CteRowProbe
                    {
                        Id = r.Id,
                        Status = r.Status
                    });

                ctes["a"].Body = db.From<CteSetOrderProbe>(db["o"])
                    .Select<CteSetOrderProbe, CteRowProbe>(o => new CteRowProbe
                    {
                        Id = o.Id,
                        Status = o.Status
                    });

                // 声明顺序即渲染顺序 ⇒ 会渲染出 WITH "b" AS (…FROM "a"…) , "a" AS (…) —— 前向引用，非法。
                // 同步点在**消费**（MergeInto → SyncDeclared），故这里才抛。
                var ex = Assert.Throws<NotSupportedException>(
                    delegate { db.From<CteRowProbe>(ctes["b", "y"]); });

                Assert.Contains("前向引用", ex.Message);
                Assert.Contains("\"a\"", ex.Message);
            }
        }

        [Fact]
        public void 定义区_依赖写在前面_顺序合法不抛()
        {
            // 正对照：把被依赖者写在前面就必须放行（守卫不能误伤）。
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<CteRowProbe, CteRowProbe> ctes = db.Ctes<CteRowProbe, CteRowProbe>("a", "b");

                ctes["a"].Body = db.From<CteSetOrderProbe>(db["o"])
                    .Select<CteSetOrderProbe, CteRowProbe>(o => new CteRowProbe
                    {
                        Id = o.Id,
                        Status = o.Status
                    });

                ctes["b"].Body = db.From<CteRowProbe>(ctes["a", "x"])
                    .Select<CteRowProbe, CteRowProbe>(r => new CteRowProbe
                    {
                        Id = r.Id,
                        Status = r.Status
                    });

                Assert.Equal(2, ctes.Count);

                string sql = db.From<CteRowProbe>(ctes["b", "y"]).ToRendered().Sql;

                Assert.StartsWith("WITH \"a\" AS (", sql);
                Assert.Equal(1, CountOccurrences(sql, "\"b\" AS ("));
            }
        }

        [Fact]
        public void 定义区_引用不存在的名字_渲染前抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<CteRowProbe> ctes = db.Ctes<CteRowProbe>("a");
                ctes["a"].Body = db.From<CteSetOrderProbe>(db["o"])
                    .Select<CteSetOrderProbe, CteRowProbe>(o => new CteRowProbe
                    {
                        Id = o.Id,
                        Status = o.Status
                    });

                // 表位本身不校验名字（CteSet 只是定义清单），引用校验发生在**组装语句时**
                // （RequireAllReferencesDefined）—— 但仍然是构建期，不留给数据库。
                IProjection<CteRowProbe> query = db.From<CteRowProbe>(ctes["nope", "x"])
                    .Select<CteRowProbe, CteRowProbe>(r => new CteRowProbe
                    {
                        Id = r.Id,
                        Status = r.Status
                    });

                NotSupportedException ex = Assert.Throws<NotSupportedException>(
                    delegate { query.ToRendered(); });
                Assert.Contains("nope", ex.Message);
            }
        }

        // ───────────────────────── hoisting（核心） ─────────────────────────

        [Fact]
        public void Insert_定义随源表位带入_落语句首()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // V29 新写法：定义区由 CTE 表位带入，用户侧**不写**任何显式挂 WITH 的调用。
                // 定义经 hoisting 提升到 InsertNode.With —— 位置规则与旧写法逐字相同。
                CteSet<CteRowProbe> ctes = db.Ctes<CteRowProbe>("a");
                ctes["a"].Body = db.From<CteSetOrderProbe>()
                    .Where<CteSetOrderProbe>(o => o.Status == "OPEN")
                    .Select<CteSetOrderProbe, CteRowProbe>(o => new CteRowProbe
                    {
                        Id = o.Id,
                        Status = o.Status
                    });

                string sql = db.InsertInto<CteInsertTargetProbe>()
                    .Columns(t => new { t.Id, t.Status })
                    .From(db.From<CteRowProbe>(ctes["a", "src"])
                        .Select<CteRowProbe, CteRowProbe>(r => new CteRowProbe
                        {
                            Id = r.Id,
                            Status = r.Status
                        }))
                    .ToRendered().Sql;

                Assert.StartsWith("WITH \"a\" AS (", sql);
                Assert.Contains("INSERT INTO \"dbo\".\"t_cte_target\"", sql);
                Assert.Contains("FROM \"a\"", sql);

                // 铁律：WITH 只出现一次，且绝不落在列清单之后（那是 INSERT 的非法位置）。
                Assert.Equal(1, CountOccurrences(sql, "WITH "));
                Assert.DoesNotContain(") WITH ", sql);
            }
        }

        [Fact]
        public void Insert_源表位带入整个定义区_不按引用裁剪()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 两个定义同属一个 CteSet，但源只用了 "b"。
                // 设计决定（V29）：带进来的是**整个定义区**，不按「本语句实际引用了谁」裁剪 ——
                // 裁剪需要反向扫树，且与「定义区是用户显式声明的」这一前提相悖。
                CteSet<CteRowProbe, CteRowProbe> ctes = db.Ctes<CteRowProbe, CteRowProbe>("a", "b");

                ctes["a"].Body = db.From<CteSetOrderProbe>()
                    .Where<CteSetOrderProbe>(o => o.Status == "OPEN")
                    .Select<CteSetOrderProbe, CteRowProbe>(o => new CteRowProbe
                    {
                        Id = o.Id,
                        Status = o.Status
                    });

                ctes["b"].Body = db.From<CteSetOrderProbe>()
                    .Where<CteSetOrderProbe>(o => o.Amount > 100m)
                    .Select<CteSetOrderProbe, CteRowProbe>(o => new CteRowProbe
                    {
                        Id = o.Id,
                        Status = o.Status
                    });

                string sql = db.InsertInto<CteInsertTargetProbe>()
                    .Columns(t => new { t.Id, t.Status })
                    .From(db.From<CteRowProbe>(ctes["b", "src"])
                        .Select<CteRowProbe, CteRowProbe>(r => new CteRowProbe
                        {
                            Id = r.Id,
                            Status = r.Status
                        }))
                    .ToRendered().Sql;

                Assert.StartsWith("WITH ", sql);
                Assert.Equal(1, CountOccurrences(sql, "WITH "));
                Assert.Equal(1, CountOccurrences(sql, "\"a\" AS ("));
                Assert.Equal(1, CountOccurrences(sql, "\"b\" AS ("));
            }
        }

        [Fact]
        public void Update_CTE作写目标_目标位写别名且WITH带入()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // CTE 作 UPDATE 的**写目标**（V29）：目标表位给 CTE 名 + 别名，类型只负责列映射。
                // TestDialect 的 SupportsDmlOnCte = true，故能过门禁（五家里只有 SQL Server 为 true）。
                CteSet<CteRowProbe> ctes = db.Ctes<CteRowProbe>("a");
                ctes["a"].Body = db.From<CteSetOrderProbe>()
                    .Where<CteSetOrderProbe>(o => o.Status == "OPEN")
                    .Select<CteSetOrderProbe, CteRowProbe>(o => new CteRowProbe
                    {
                        Id = o.Id,
                        Status = o.Status
                    });

                // ★ 本用例验的是「CTE 作写目标时 WITH 的搬移」，与行范围无关 ⇒ AllowAllRows()
                //   显式声明意图（没写会被 DmlRowScopeGuard 拦在更前面）。
                string sql = db.Update<CteRowProbe>(ctes["a", "t"])
                    .Set<string>(t => t.Status, "DONE")
                    .AllowAllRows()
                    .ToRendered().Sql;

                Assert.StartsWith("WITH \"a\" AS (", sql);
                Assert.Equal(1, CountOccurrences(sql, "WITH "));

                // 目标位只写**别名**（SQL Server 的目标位不认 `UPDATE t AS a`，原因见 SqlServerRenderer），
                // 真实表引用（这里是 CTE 名）交给紧随其后的 FROM 段。
                Assert.Contains("UPDATE \"t\"", sql);
                Assert.Contains("SET \"t\".\"Status\" = ", sql);
                Assert.Contains("FROM \"a\" AS \"t\"", sql);
            }
        }

        [Fact]
        public void Delete_CTE作写目标_WITH带入且FROM给CTE名()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<CteRowProbe> ctes = db.Ctes<CteRowProbe>("a");
                ctes["a"].Body = db.From<CteSetOrderProbe>()
                    .Where<CteSetOrderProbe>(o => o.Status == "OPEN")
                    .Select<CteSetOrderProbe, CteRowProbe>(o => new CteRowProbe
                    {
                        Id = o.Id,
                        Status = o.Status
                    });

                string sql = db.Delete<CteRowProbe>(ctes["a", "t"])
                    .Where(t => t.Status == "OPEN")
                    .ToRendered().Sql;

                Assert.StartsWith("WITH \"a\" AS (", sql);
                Assert.Equal(1, CountOccurrences(sql, "WITH "));
                Assert.Contains("DELETE FROM \"a\" AS \"t\"", sql);
            }
        }

        // ═══════════════ 多表 DML 的**源表位**带 CTE（V29 尾巴 / P19） ═══════════════
        //
        // 覆盖缺口：既有 10 条用例里，CTE 只出现在「写目标位」与「单表 INSERT 的源位」；
        // **多表 DML 的源表位带 CTE**（db.From<T1,T2>(db["p"], ctes[名,别名])）从没被测到。
        // 该路径的关键契约是 **hoisting**：定义挂在**转向前的 SelectNode.With** 上，
        // 必须由 Update/Delete 转向逻辑搬进 DML 语句节点 —— 漏搬就渲染出
        // 「引用了 CTE 却没有 WITH」的悬空引用（静默错 SQL）。
        //
        // ⚠️ 表池成员（FromTableRef）与 FROM 主表（FromNode.CteName）是**两条不同的路**：
        // 前者走 SqlNodeInspector.VisitFrom 的表池分支，后者走 from.CteName 分支。两条都要守。

        [Fact]
        public void 多表Update_源表位带CTE_WITH提升到语句首()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<CteRowProbe> ctes = BuildOpenOrderCte(db, "a");

                // 目标 = 物理表 t_cte_target(t)，关联 = 物理表 t_cte_material(m)，源 = CTE a
                string sql = db.From<CteInsertTargetProbe, CteJoinProbe, CteRowProbe>(
                        db["t"], db["m"], ctes["a", "s"])
                    .Where<CteInsertTargetProbe, CteJoinProbe, CteRowProbe>(
                        (t, m, s) => t.Id == m.OrderId && m.OrderId == s.Id)
                    .Update<CteInsertTargetProbe>()
                    .Set<string>(t => t.Status, "DONE")
                    .ToRendered().Sql;

                Assert.StartsWith("WITH \"a\" AS (", sql);

                // hoisting 铁律：WITH 有且只有一次载体，且绝不落在语句中途。
                Assert.Equal(1, CountOccurrences(sql, "WITH "));
                Assert.DoesNotContain(") WITH ", sql);

                // 三个表位都要真的出现在 SQL 里（源位的 CTE 名必须以表位形式落地）。
                Assert.Contains("UPDATE \"t\"", sql);
                Assert.Contains("t_cte_material", sql);
                Assert.Contains("\"a\" AS \"s\"", sql);
            }
        }

        [Fact]
        public void 多表Delete_源表位带CTE_WITH提升到语句首()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<CteRowProbe> ctes = BuildOpenOrderCte(db, "a");

                string sql = db.From<CteInsertTargetProbe, CteJoinProbe, CteRowProbe>(
                        db["t"], db["m"], ctes["a", "s"])
                    .Where<CteInsertTargetProbe, CteJoinProbe, CteRowProbe>(
                        (t, m, s) => t.Id == m.OrderId && m.OrderId == s.Id)
                    .Delete<CteInsertTargetProbe>()
                    .ToRendered().Sql;

                Assert.StartsWith("WITH \"a\" AS (", sql);
                Assert.Equal(1, CountOccurrences(sql, "WITH "));
                Assert.DoesNotContain(") WITH ", sql);
                Assert.Contains("DELETE \"t\"", sql);
                Assert.Contains("\"a\" AS \"s\"", sql);
            }
        }

        /// <summary>
        /// 两个源表位**都**是 CTE：验证多定义并入时 WITH 仍只出现一次（不重复、不嵌套）。
        /// </summary>
        [Fact]
        public void 多表Update_双CTE源表位_两个定义并列且WITH只一次()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CteSet<CteRowProbe, CteRowProbe> ctes = db.Ctes<CteRowProbe, CteRowProbe>("a", "b");
                ctes["a"].Body = ProjectOpenOrder(db);
                ctes["b"].Body = ProjectOpenOrder(db);

                string sql = db.From<CteInsertTargetProbe, CteRowProbe, CteRowProbe>(
                        db["t"], ctes["a", "x"], ctes["b", "y"])
                    .Where<CteInsertTargetProbe, CteRowProbe, CteRowProbe>(
                        (t, x, y) => t.Id == x.Id && x.Id == y.Id)
                    .Update<CteInsertTargetProbe>()
                    .Set<string>(t => t.Status, "DONE")
                    .ToRendered().Sql;

                Assert.StartsWith("WITH ", sql);
                Assert.Equal(1, CountOccurrences(sql, "WITH "));
                Assert.Contains("\"a\" AS ", sql);
                Assert.Contains("\"b\" AS ", sql);
                Assert.Contains("\"a\" AS \"x\"", sql);
                Assert.Contains("\"b\" AS \"y\"", sql);
            }
        }

        /// <summary>
        /// 守卫：源表位引用了 CTE，但定义区里**没有**这个名字 → 渲染前抛（不得静默产悬空引用）。
        /// <para>
        /// 这道守卫落在 <c>CteSet.RequireAllReferencesDefined</c>，调用点在转向后的 <c>Render()</c>，
        /// 所以抛点是**渲染前**而非构建期 —— 与本库其它「名字存在性」守卫同一阶段
        /// （构建期能拦的都已前移，唯名字存在性依赖「整条语句最终引用了谁」，只能到渲染前）。
        /// </para>
        /// </summary>
        [Fact]
        public void 多表Update_源表位引用未定义CTE_渲染前抛()
        {
            using (WaahDBLContext db = CreateContext())
            {
                // 声明但**不装载** ⇒ 定义区为空，而表位引用了 "a"。
                CteSet<CteRowProbe> ctes = db.Ctes<CteRowProbe>("a");

                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<CteInsertTargetProbe, CteJoinProbe, CteRowProbe>(
                            db["t"], db["m"], ctes["a", "s"])
                        .Where<CteInsertTargetProbe, CteJoinProbe, CteRowProbe>(
                            (t, m, s) => t.Id == m.OrderId && m.OrderId == s.Id)
                        .Update<CteInsertTargetProbe>()
                        .Set<string>(t => t.Status, "DONE")
                        .ToRendered();
                });
            }
        }

        /// <summary>造一个「OPEN 订单」CTE 定义区（单定义）。</summary>
        private static CteSet<CteRowProbe> BuildOpenOrderCte(WaahDBLContext db, string name)
        {
            CteSet<CteRowProbe> ctes = db.Ctes<CteRowProbe>(name);
            ctes[name].Body = ProjectOpenOrder(db);
            return ctes;
        }

        /// <summary>「OPEN 订单」投影（cte 行类型）。</summary>
        private static IProjection<CteRowProbe> ProjectOpenOrder(WaahDBLContext db)
        {
            return db.From<CteSetOrderProbe>()
                .Where<CteSetOrderProbe>(o => o.Status == "OPEN")
                .Select<CteSetOrderProbe, CteRowProbe>(o => new CteRowProbe
                {
                    Id = o.Id,
                    Status = o.Status
                });
        }
    }
}
