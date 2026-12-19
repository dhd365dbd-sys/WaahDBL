using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.EmptyStringWrite
{
    /// <summary>空串写入载体：<c>waahdbltest.smoke_emptystr</c>（id + 一个可空字符串列）。</summary>
    [Table("smoke_emptystr", Schema = RealDbTargets.TestSchema)]
    public class SmokeEmptyStringRow
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>字符串列（Oracle 上存不下空串）。</summary>
        [Column(Name = "s")]
        public string S { get; set; }
    }

    /// <summary>
    /// <b>空字符串写入的真库契约</b>（D187）。
    /// <para>
    /// Oracle 把 <c>''</c> 当作 <c>NULL</c>：写入 <c>""</c> 不报错，读回来是 <c>NULL</c> ——
    /// 调用方以为存了空串，实际存的是「没有值」。修复前这是<b>静默改值</b>：
    /// 同一份实体在另四家能往返出 <c>""</c>，只有 Oracle 变成 <c>NULL</c>。
    /// </para>
    /// <para>
    /// 现在写入侧在<b>绑定/灌数之前</b>否决（<see cref="WaahDBL.Dialect.EmptyStringWriteGuard"/>），
    /// 单行与批量两条通道都覆盖。本组用例锁三件事：
    /// ① Oracle 上单行/批量/更新写空串都抛；
    /// ② 另四家照常往返出空串（没被误伤）；
    /// ③ Oracle 写 <c>null</c> 仍是正常路径（唯一的「没有值」表达）。
    /// </para>
    /// </summary>
    public class EmptyStringWriteTests
    {
        private const string TableName = "smoke_emptystr";

        /// <summary>Oracle：单行插入空串 ⇒ 构建期否决。</summary>
        [RealDbFact(DbEngine.Oracle)]
        public void Oracle_单行插入空串_否决()
        {
            Run(DbEngine.Oracle, delegate(WaahDBLContext db)
            {
                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<SmokeEmptyStringRow>()
                        .Values(new List<SmokeEmptyStringRow> { new SmokeEmptyStringRow { Id = 1, S = "" } })
                        .Execute();
                });

                Assert.Contains("空字符串", error.Message);
                Assert.Contains("null", error.Message);

                // 一行都没写进去（失败发生在渲染/绑定阶段，不是执行到一半）。
                Assert.Equal(0L, db.From<SmokeEmptyStringRow>().Count());
            });
        }

        /// <summary>
        /// Oracle：<b>位置式</b> <c>Columns(...).Values(1, "")</c> 同样否决。
        /// <para>
        /// 与实体重载走的是两个不同的重载（参数分别来自调用实参与实体属性），
        /// 只测其中一条会漏掉另一条 —— 变异验证时实测过：实体重载红了，位置式仍然是绿的。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void Oracle_位置式Values写入空串_否决()
        {
            Run(DbEngine.Oracle, delegate(WaahDBLContext db)
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<SmokeEmptyStringRow>()
                        .Columns(x => new { x.Id, x.S })
                        .Values(new SmokeEmptyStringRow { Id = 1, S = "" })
                        .Execute();
                });

                Assert.Equal(0L, db.From<SmokeEmptyStringRow>().Count());
            });
        }

        /// <summary>Oracle：批量更新（<c>Set(列).Values(行集合)</c>）写空串同样否决。</summary>
        [RealDbFact(DbEngine.Oracle)]
        public void Oracle_批量更新写空串_否决()
        {
            Run(DbEngine.Oracle, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeEmptyStringRow>()
                    .Values(new List<SmokeEmptyStringRow>
                    {
                        new SmokeEmptyStringRow { Id = 1, S = "a" },
                        new SmokeEmptyStringRow { Id = 2, S = "b" }
                    })
                    .Execute();

                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Update<SmokeEmptyStringRow>()
                        .Set(x => x.S)
                        .Values(new List<SmokeEmptyStringRow>
                        {
                            new SmokeEmptyStringRow { Id = 1, S = "" },
                            new SmokeEmptyStringRow { Id = 2, S = "c" }
                        })
                        .Execute();
                });

                // 一行都没改（失败发生在执行前）。
                Assert.Equal("a", db.From<SmokeEmptyStringRow>().Where(x => x.Id == 1).Select(x => x.S).Single());
            });
        }

        /// <summary>Oracle：批量通道同样否决（它不经过 ParameterBinder，是独立的一条路）。</summary>
        [RealDbFact(DbEngine.Oracle)]
        public void Oracle_批量插入空串_否决()
        {
            Run(DbEngine.Oracle, delegate(WaahDBLContext db)
            {
                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<SmokeEmptyStringRow>()
                        .Values(new List<SmokeEmptyStringRow>
                        {
                            new SmokeEmptyStringRow { Id = 1, S = "ok" },
                            new SmokeEmptyStringRow { Id = 2, S = "" }
                        })
                        .ExecuteBulk(new BulkConfig { Strategy = BulkStrategy.ForceMultiRow });
                });

                Assert.Contains("空字符串", error.Message);
                Assert.Equal(0L, db.From<SmokeEmptyStringRow>().Count());
            });
        }

        /// <summary>Oracle：更新成空串同样否决（别只堵 Insert）。</summary>
        [RealDbFact(DbEngine.Oracle)]
        public void Oracle_更新为空串_否决()
        {
            Run(DbEngine.Oracle, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeEmptyStringRow>()
                    .Values(new List<SmokeEmptyStringRow> { new SmokeEmptyStringRow { Id = 1, S = "ok" } })
                    .Execute();

                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.Update<SmokeEmptyStringRow>()
                        .Set(x => x.S, "")
                        .Where(x => x.Id == 1)
                        .Execute();
                });

                Assert.Equal("ok", db.From<SmokeEmptyStringRow>().Where(x => x.Id == 1).Select(x => x.S).Single());
            });
        }

        /// <summary>Oracle：写 <c>null</c> 是正常路径（「没有值」的唯一表达）。</summary>
        [RealDbFact(DbEngine.Oracle)]
        public void Oracle_写null_正常()
        {
            Run(DbEngine.Oracle, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeEmptyStringRow>()
                    .Values(new List<SmokeEmptyStringRow> { new SmokeEmptyStringRow { Id = 1, S = null } })
                    .Execute();

                Assert.Null(db.From<SmokeEmptyStringRow>().Where(x => x.Id == 1).Select(x => x.S).Single());
            });
        }

        /// <summary>另四家：空串照常往返（门禁只对「没有空串概念」的方言生效）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 支持空串的方言_写入并读回(DbEngine engine)
        {
            if (engine == DbEngine.Oracle)
            {
                return;
            }

            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeEmptyStringRow>()
                    .Values(new List<SmokeEmptyStringRow>
                    {
                        new SmokeEmptyStringRow { Id = 1, S = "" },
                        new SmokeEmptyStringRow { Id = 2, S = null }
                    })
                    .Execute();

                List<SmokeEmptyStringRow> rows = db.From<SmokeEmptyStringRow>()
                    .Select(x => x)
                    .OrderBy<SmokeEmptyStringRow>(x => new object[] { x.Id })
                    .ToList();

                Assert.Equal("", rows[0].S);
                Assert.Null(rows[1].S);
            });
        }

        // ───────────────────── D202：值位的空串（读/算，不是写） ─────────────────────

        /// <summary>
        /// Oracle：查询表达式里的空串<b>值位</b>同样否决（D202）。
        /// <para>
        /// 写入侧 D187 已经堵住，但「<c>SELECT ''</c>」「<c>COALESCE(x, '')</c>」是<b>读</b>路径 ——
        /// 它们不经过写入守卫，之前会静默变 NULL：投影出来是 NULL、兜底失效、<c>LENGTH('')</c> 得 NULL。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void Oracle_查询值位空串_否决()
        {
            Run(DbEngine.Oracle, delegate(WaahDBLContext db)
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<SmokeEmptyStringRow>().Select(x => new { V = "" }).ToRendered();
                });

                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<SmokeEmptyStringRow>()
                        .Select(x => new { V = Sql.Func.Coalesce(x.S, "") })
                        .ToRendered();
                });

                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<SmokeEmptyStringRow>()
                        .Select(x => new { V = Sql.Func.Length("") })
                        .ToRendered();
                });
            });
        }

        /// <summary>
        /// 另四家：查询值位的空串照常往返 —— 包括 <c>COALESCE(x, '')</c> 的兜底<b>真的生效</b>。
        /// <para>
        /// 这条与 Oracle 形成对照：同样是 <c>COALESCE(列, '')</c>，四家得到 <c>""</c>，
        /// Oracle 得到 <c>NULL</c>（兜底失效）。这正是「能力位决定行为」的证据。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 支持空串的方言_查询值位空串_读回空串(DbEngine engine)
        {
            if (engine == DbEngine.Oracle)
            {
                return;
            }

            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeEmptyStringRow>()
                    .Values(new List<SmokeEmptyStringRow> { new SmokeEmptyStringRow { Id = 1, S = null } })
                    .Execute();

                Assert.Equal("", db.From<SmokeEmptyStringRow>().Select(x => new { V = "" }).First().V);

                Assert.Equal(
                    "",
                    db.From<SmokeEmptyStringRow>()
                        .Select(x => new { V = Sql.Func.Coalesce(x.S, "") })
                        .First().V);

                Assert.Equal(
                    0,
                    db.From<SmokeEmptyStringRow>().Select(x => new { V = Sql.Func.Length("") }).First().V);
            });
        }

        /// <summary>
        /// 五家：拼接与 <c>Replace</c> 的「删除」语义里的空串<b>不许拦</b>（D202 的反向保证）。
        /// <para>
        /// Oracle 的 <c>||</c> 把 NULL 当空串（<c>'a-b' || ''</c> 仍是 <c>'a-b'</c>），
        /// <c>REPLACE(s, '-', '')</c> 的替换串为 NULL 时语义正是「删除」——
        /// 这两类如果被拦，就是在正常的跨库代码上制造编译错误。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 五方言_拼接与Replace的空串_照常执行(DbEngine engine)
        {
            Run(engine, delegate(WaahDBLContext db)
            {
                db.InsertInto<SmokeEmptyStringRow>()
                    .Values(new List<SmokeEmptyStringRow> { new SmokeEmptyStringRow { Id = 1, S = "a-b" } })
                    .Execute();

                Assert.Equal(
                    "a-b",
                    db.From<SmokeEmptyStringRow>().Select(x => new { V = x.S + "" }).First().V);

                Assert.Equal(
                    "a-b",
                    db.From<SmokeEmptyStringRow>()
                        .Select(x => new { V = Sql.Func.Concat(x.S, "") })
                        .First().V);

                Assert.Equal(
                    "ab",
                    db.From<SmokeEmptyStringRow>()
                        .Select(x => new { V = Sql.Func.Replace(x.S, "-", "") })
                        .First().V);
            });
        }

        private static void Run(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                try
                {
                    body(db);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql("DROP TABLE " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName));
            }
            catch
            {
                // 表本来就不存在 —— 清理阶段不关心原因。
            }
        }

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + TableName + "]"
                        + " ([id] int NOT NULL PRIMARY KEY, [s] nvarchar(50) NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + TableName + "`"
                        + " (`id` int NOT NULL PRIMARY KEY, `s` varchar(50) NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"s\" VARCHAR2(50) NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + TableName + "\""
                        + " (\"id\" INTEGER NOT NULL PRIMARY KEY, \"s\" TEXT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + TableName + "\""
                        + " (\"id\" int NOT NULL PRIMARY KEY, \"s\" varchar(50) NULL)";
            }
        }
    }
}
