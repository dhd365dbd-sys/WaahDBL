using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.TempTable
{
    /// <summary>
    /// 「确认临时表还在」用的行类型：<b>本文件私有的实体表</b>（<c>waahdbltest.vf_entity</c>）。
    /// <para>
    /// 为什么不复用 <c>smoke_order</c> 那套种子：那三张表由 <c>RealDbJoinScratch</c> 管理，
    /// 多个测试类会并行地 <c>Drop + Create</c> 它们 —— 本文件再插一脚，别人的用例会在半途被删表
    /// （实测：加上本文件后，联表用例在 Oracle 上偶发 <c>ORA-00942</c>）。
    /// 自带一张只有本文件碰的表，测试之间才真正互不干扰。
    /// </para>
    /// </summary>
    [Table("smoke_vf_entity", Schema = RealDbTargets.TestSchema)]
    public class VerifyRow
    {
        /// <summary>主键（非自增：临时表要能原样带过来）。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>业务名字（字符串，便于一眼看出「读到的是哪张表」）。</summary>
        [Column(Name = "name", Length = 50)]
        public string Name { get; set; }
    }

    /// <summary>多表 From 的第二个类型（只需元数据；表不必存在 —— 守卫在拼 SQL 之前就抛）。</summary>
    [Table("smoke_vf_other", Schema = RealDbTargets.TestSchema)]
    public class VerifyOther
    {
        /// <summary>主键。</summary>
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        /// <summary>名字。</summary>
        [Column(Name = "name", Length = 50)]
        public string Name { get; set; }
    }

    /// <summary>
    /// <b>临时表「还在不在」的两种确认方式</b>：显式 <c>hot.VerifyExists()</c> 与
    /// 选项 <c>WaahDBLOptions.VerifyTempTableExistsOnUse</c>（默认关闭）。
    /// <para>
    /// 要防的具体事故：临时表被<b>外部</b>删掉（人工 DROP / 清理工具 / 会话被重置），
    /// 而 <c>TempTable</c> 对象并不知道。此时在 MySQL / PG / SQLite 上，同名实体表会「接住」
    /// 这个名字 —— 语句<b>不报错</b>，只是读写悄悄换到了业务表上。
    /// </para>
    /// <para>
    /// 每条用例都同时断言三件事：① 该抛的抛了；② 该通过的通过了（防误报）；
    /// ③ <b>实体表内容原样</b>（防「确认」本身把数据碰坏，也防语句偷偷落到实体表）。
    /// </para>
    /// </summary>
    public class TempTableVerifyTests
    {
        private const string EntityName = "smoke_vf_entity";

        // ───────────────────────── 显式 VerifyExists ─────────────────────────

        /// <summary>
        /// <b>表还在 ⇒ 通过，且不改任何数据。</b>
        /// <para>
        /// 顺带钉住「返回自身可链式」与「不产生副作用」：确认动作必须是只读的，
        /// 若哪天有人把探测写成「建张同名表试试」，这条会立刻抓到（行数/内容都会变）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void VerifyExists_表在时通过且数据未变(DbEngine engine)
        {
            WithEntity(engine, db =>
            {
                using (TempTable<VerifyRow> hot = db.TempTable<VerifyRow>("vf_solo").Create())
                {
                    db.InsertInto<VerifyRow>(hot).Values(TempRows(1, 2)).Execute();

                    // 链式返回自身；不抛即为通过。
                    Assert.Same(hot, hot.VerifyExists());

                    // ★ 内容必须原样（抓「确认动作顺手写坏了数据」）。
                    Assert.Equal("1:T-1,2:T-2", ReadTemp(db, hot));

                    // 再确认一次：连续调用没有副作用。
                    hot.VerifyExists();
                    Assert.Equal(2L, db.From<VerifyRow>(hot).Count());
                }
            });
        }

        /// <summary>
        /// <b>异步版：表还在 ⇒ 通过，且不改数据</b>（P40）。
        /// <para>
        /// 与同步版<b>同一判据</b>（五家各不相同，见各 provider 注释）—— 这里复用同一套
        /// 实体/临时表准备，只把确认动作换成 <c>VerifyExistsAsync()</c>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async System.Threading.Tasks.Task VerifyExistsAsync_表在时通过且数据未变(DbEngine engine)
        {
            await WithEntityAsync(engine, async delegate(WaahDBLContext db)
            {
                using (TempTable<VerifyRow> hot = db.TempTable<VerifyRow>("vf_solo").Create())
                {
                    db.InsertInto<VerifyRow>(hot).Values(TempRows(1, 2)).Execute();

                    TempTable<VerifyRow> same = await hot.VerifyExistsAsync();

                    Assert.Same(hot, same);
                    Assert.Equal("1:T-1,2:T-2", ReadTemp(db, hot));

                    // 连续调用同样没有副作用。
                    await hot.VerifyExistsAsync();
                    Assert.Equal(2L, db.From<VerifyRow>(hot).Count());
                }
            });
        }

        /// <summary>
        /// <b>异步版：表被外部删掉 ⇒ 抛</b>，且消息与同步版<b>逐字一致</b>
        /// （同一个事实不该因为同步/异步而说法不同）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async System.Threading.Tasks.Task VerifyExistsAsync_外部删除后抛(DbEngine engine)
        {
            await WithEntityAsync(engine, async delegate(WaahDBLContext db)
            {
                using (TempTable<VerifyRow> hot = db.TempTable<VerifyRow>("vf_solo").Create())
                {
                    db.InsertInto<VerifyRow>(hot).Values(TempRows(1)).Execute();
                    DropExternally(engine, db, hot);

                    InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
                        delegate { return hot.VerifyExistsAsync(); });

                    Assert.Contains("已不存在", error.Message);
                    Assert.Contains("vf_solo", error.Message);
                }
            });
        }

        /// <summary><b>异步版：已释放的表位 ⇒ 抛</b>（与同步版同一条守卫）。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public async System.Threading.Tasks.Task VerifyExistsAsync_已释放后抛()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                TempTable<VerifyRow> hot = db.TempTable<VerifyRow>("vf_async_dropped").Create();
                hot.Drop();

                InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
                    delegate { return hot.VerifyExistsAsync(); });

                Assert.Contains("已释放", error.Message);
            }
        }

        /// <summary>
        /// <b>表被外部删掉 ⇒ VerifyExists 抛</b>（这是 <c>IsDropped</c> 看不见的那一类）。
        /// <para>
        /// 断言消息里出现「已不存在」：这句话是给排查的人看的 ——
        /// 没有它，用户只会看到「表不存在」而误以为自己写错了表名。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void VerifyExists_外部删除后抛(DbEngine engine)
        {
            WithEntity(engine, db =>
            {
                using (TempTable<VerifyRow> hot = db.TempTable<VerifyRow>("vf_solo").Create())
                {
                    db.InsertInto<VerifyRow>(hot).Values(TempRows(1)).Execute();
                    Assert.Equal(1L, db.From<VerifyRow>(hot).Count());

                    DropExternally(engine, db, hot);

                    InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                        delegate { hot.VerifyExists(); });

                    Assert.Contains("已不存在", error.Message);
                    Assert.Contains("vf_solo", error.Message);
                }
            });
        }

        /// <summary>
        /// <b>同名实体表在也没用：VerifyExists 认的是「临时表」，不是「这个名字能解析」。</b>
        /// <para>
        /// 这条是<b>核心正确性</b>。MySQL 上尤其容易写错：<c>SELECT … FROM 表</c> 在
        /// 「临时表已被删、同名实体表还在」时<b>照样成功</b>（临时表遮蔽实体表，删了以后名字落到实体表），
        /// 用它当判据就会把最危险的情况判成「还在」。所以 MySQL 的判据是
        /// <c>SHOW CREATE TABLE</c> 的输出里有没有 <c>TEMPORARY</c>（真库实测出的唯一只读判据）。
        /// </para>
        /// <para>
        /// 反方向也要断言：临时表与实体表<b>同时存在时必须通过</b> —— 误报会把正常代码全弄红。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void VerifyExists_同名实体表在也骗不过(DbEngine engine)
        {
            WithEntity(engine, db =>
            {
                // 临时表刻意起成与实体表同名 —— 最容易漂移的局面。
                using (TempTable<VerifyRow> hot = db.TempTable<VerifyRow>(EntityName).Create())
                {
                    db.InsertInto<VerifyRow>(hot).Values(TempRows(1, 2)).Execute();

                    // ① 两者并存：必须通过。
                    hot.VerifyExists();

                    // ② 只删临时表：实体表还在，这个名字照样能解析。
                    DropExternally(engine, db, hot);
                    Assert.Equal("1:P-1,2:P-2", ReadEntity(db));

                    // ③ 必须仍然抛：认得是临时表，不是名字。
                    Assert.Throws<InvalidOperationException>(delegate { hot.VerifyExists(); });

                    // ④ 确认过程本身不得碰实体表。
                    Assert.Equal("1:P-1,2:P-2", ReadEntity(db));
                }
            });
        }

        // ───────────────────────── 选项：自动探测（默认关闭） ─────────────────────────

        /// <summary>
        /// <b>选项关闭（默认）：完全不探测</b> —— 旧表位照样能渲染。
        /// <para>
        /// 为什么「不抛」才是正确预期：关掉意味着<b>渲染保持离线</b>
        /// （<c>ToRendered()</c> 不需要连接）。若这里意外抛了，说明有人给默认路径加了一次
        /// 数据库往返 —— 那会让所有离线渲染（生成脚本、CI 断言、日志）统统失效。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 选项关闭_不探测_旧表位仍可离线渲染(DbEngine engine)
        {
            WithEntity(engine, db =>
            {
                Assert.False(db.Options.VerifyTempTableExistsOnUse);

                using (TempTable<VerifyRow> hot = db.TempTable<VerifyRow>("vf_solo").Create())
                {
                    TableSlot slot = hot.Slot;
                    db.InsertInto<VerifyRow>(hot).Values(TempRows(1)).Execute();
                    DropExternally(engine, db, hot);

                    RenderedSql rendered = db.From<VerifyRow>(slot).ToRendered();
                    Assert.Contains(hot.MappedName, rendered.Sql);

                    Assert.Equal("1:P-1,2:P-2", ReadEntity(db));
                }
            });
        }

        /// <summary>
        /// <b>选项开启：所有入口在拼 SQL 之前就拒绝</b>（8 条路径逐个断言）。
        /// <para>
        /// 必须<b>逐个入口</b>测，不能只测 <c>From</c>：上一轮就是因为只加了
        /// <c>TableSlotResolver</c> 一处，<c>Upsert</c>（它不走 resolver）成了唯一漏网的
        /// —— 而它恰恰是写入。
        /// </para>
        /// <para>
        /// 还要断言实体表<b>内容原样</b>：这条路径一旦漏掉探测，语句就会落到同名实体表上。
        /// 「抛没抛」和「数据有没有被改」是两件事，都得验。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 选项开启_旧表位在所有入口都被拒(DbEngine engine)
        {
            WithEntity(engine, db =>
            {
                using (TempTable<VerifyRow> hot = db.TempTable<VerifyRow>(EntityName).Create())
                {
                    db.InsertInto<VerifyRow>(hot).Values(TempRows(1, 2)).Execute();

                    TableSlot plain = hot.Slot;
                    TableSlot aliased = hot.As("o");

                    DropExternally(engine, db, hot);

                    db.Options.VerifyTempTableExistsOnUse = true;

                    // ① 单表查询（现取表位）
                    Assert.Throws<InvalidOperationException>(delegate { db.From<VerifyRow>(plain); });

                    // ② 单表查询（别名视图）
                    Assert.Throws<InvalidOperationException>(delegate { db.From<VerifyRow>(aliased); });

                    // ③ 多表查询
                    Assert.Throws<InvalidOperationException>(
                        delegate { db.From<VerifyRow, VerifyOther>(aliased, db["x"]); });

                    // ④ 插入
                    Assert.Throws<InvalidOperationException>(delegate { db.InsertInto<VerifyRow>(plain); });

                    // ⑤ 更新
                    Assert.Throws<InvalidOperationException>(delegate { db.Update<VerifyRow>(plain); });

                    // ⑥ 删除
                    Assert.Throws<InvalidOperationException>(delegate { db.Delete<VerifyRow>(plain); });

                    // ⑦ UPSERT（不走 TableSlotResolver 的那个漏点）
                    Assert.Throws<InvalidOperationException>(delegate { db.Upsert<VerifyRow>(plain); });

                    // ⑧ TRUNCATE（DDL 入口，也不走 resolver）
                    Assert.Throws<InvalidOperationException>(delegate { db.Truncate<VerifyRow>(plain); });

                    // ★ 实体表原封不动：没有临时表那两行，也没有被改过。
                    Assert.Equal("1:P-1,2:P-2", ReadEntity(db));
                }
            });
        }

        /// <summary>
        /// <b>选项开启时，临时表还在就照常放行</b>（防「一开开关全炸」）。
        /// <para>
        /// 这一步常被忽略：只用「表不存在」的场景验证「会抛」，证明不了开关可用 ——
        /// 探测实现里一个写反的布尔就能让所有正常查询全部失败，而前面那些用例照样全绿。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 选项开启_表还在时照常工作(DbEngine engine)
        {
            WithEntity(engine, db =>
            {
                db.Options.VerifyTempTableExistsOnUse = true;

                using (TempTable<VerifyRow> hot = db.TempTable<VerifyRow>(EntityName).Create())
                {
                    db.InsertInto<VerifyRow>(hot).Values(TempRows(1, 2)).Execute();

                    // 读：每次构造都会探测一次（表在 ⇒ 通过），数据照旧。
                    Assert.Equal("1:T-1,2:T-2", string.Join(",", db.From<VerifyRow>(hot.As("o"))
                        .Select(r => new { r.Id, r.Name })
                        .OrderBy(r => new object[] { r.Id })
                        .ToList()
                        .Select(r => r.Id + ":" + r.Name)));

                    // 写：探测在拼 SQL 之前，不能顺手把语句拦掉。
                    int updated = db.Update<VerifyRow>(hot)
                        .Set(r => r.Name, "DONE")
                        .Where(r => r.Id == 1)
                        .Execute();

                    Assert.Equal(1, updated);
                    Assert.Equal("1:DONE,2:T-2", ReadTemp(db, hot));
                }

                // ★ 实体表仍在 2 行、没被那次更新碰过。
                //   必须写在 using 之外：MySQL 上同名临时表会**遮蔽**实体表，
                //   作用域内读实体表读到的是临时表那几行（实测），验不出东西。
                Assert.Equal("1:P-1,2:P-2", ReadEntity(db));
            });
        }

        // ───────────────────────── 辅助 ─────────────────────────

        private static List<VerifyRow> TempRows(params int[] ids)
        {
            List<VerifyRow> rows = new List<VerifyRow>();
            for (int i = 0; i < ids.Length; i++)
            {
                rows.Add(new VerifyRow { Id = ids[i], Name = "T-" + ids[i] });
            }

            return rows;
        }

        /// <summary>读临时表（作用域内必须用它：同名时 <c>db.From&lt;T&gt;()</c> 会被临时表遮蔽）。</summary>
        private static string ReadTemp(WaahDBLContext db, TempTable<VerifyRow> hot)
        {
            return string.Join(",", db.From<VerifyRow>(hot)
                .Select(r => new { r.Id, r.Name })
                .OrderBy(r => new object[] { r.Id })
                .ToList()
                .Select(r => r.Id + ":" + r.Name));
        }

        /// <summary>读实体表（只在临时表不存在时调用 —— 否则 MySQL / SQLite 会被同名临时表遮蔽）。</summary>
        private static string ReadEntity(WaahDBLContext db)
        {
            return string.Join(",", db.From<VerifyRow>()
                .Select(r => new { r.Id, r.Name })
                .OrderBy(r => new object[] { r.Id })
                .ToList()
                .Select(r => r.Id + ":" + r.Name));
        }

        /// <summary>
        /// 建好「本文件私有」的实体表并灌 2 行（<c>1:P-1</c> / <c>2:P-2</c>），结束后删掉。
        /// <para>种子值刻意与临时表的 <c>T-*</c> 区分开：任何「读到错表」都会立刻显形。</para>
        /// </summary>
        /// <summary><see cref="WithEntity"/> 的异步版 —— 只多一个 <c>await</c>，准备与清理逐句相同。</summary>
        private static async System.Threading.Tasks.Task WithEntityAsync(
            DbEngine engine, Func<WaahDBLContext, System.Threading.Tasks.Task> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                db.InsertInto<VerifyRow>().Values(new List<VerifyRow>
                {
                    new VerifyRow { Id = 1, Name = "P-1" },
                    new VerifyRow { Id = 2, Name = "P-2" }
                }).Execute();

                Assert.Equal("1:P-1,2:P-2", ReadEntity(db));

                try
                {
                    await body(db);
                }
                finally
                {
                    DropQuietly(engine, db);
                }
            }
        }

        private static void WithEntity(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                db.InsertInto<VerifyRow>().Values(new List<VerifyRow>
                {
                    new VerifyRow { Id = 1, Name = "P-1" },
                    new VerifyRow { Id = 2, Name = "P-2" }
                }).Execute();

                Assert.Equal("1:P-1,2:P-2", ReadEntity(db));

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
                db.Ado.ExecuteSql(DropDdl(engine));
            }
            catch
            {
                // 不存在 / 无权限都不会影响后续 CREATE 的判定（真建不出来会在下一步报出来）。
            }
        }

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[" + EntityName + "] ("
                        + "[id] int NOT NULL PRIMARY KEY, [name] nvarchar(50) NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`" + EntityName + "` ("
                        + "`id` int NOT NULL PRIMARY KEY, `name` varchar(50) NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_" + EntityName + "\" ("
                        + "\"id\" NUMBER(10) NOT NULL PRIMARY KEY, \"name\" VARCHAR2(50))";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_" + EntityName + "\" ("
                        + "\"id\" INTEGER NOT NULL PRIMARY KEY, \"name\" TEXT)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"" + EntityName + "\" ("
                        + "\"id\" int NOT NULL PRIMARY KEY, \"name\" varchar(50))";
            }
        }

        private static string DropDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "DROP TABLE IF EXISTS [waahdbltest].[" + EntityName + "]";

                case DbEngine.MySql:
                    return "DROP TABLE IF EXISTS `waahdbltest`.`" + EntityName + "`";

                case DbEngine.Oracle:
                    // ORA-00942 = 表不存在；其余错误照抛（不能把「没权限」当「不存在」吞掉）。
                    return "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_" + EntityName + "\"'; "
                        + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;";

                case DbEngine.Sqlite:
                    return "DROP TABLE IF EXISTS \"waahdbltest_" + EntityName + "\"";

                default:
                    return "DROP TABLE IF EXISTS \"waahdbltest\".\"" + EntityName + "\"";
            }
        }

        /// <summary>
        /// 模拟「临时表在外部被删掉」：绕过 <c>TempTable</c> 自己的状态标记，直接发方言删表语句。
        /// <para>
        /// Oracle 的 GTT 有数据时不能直接 DROP（<c>ORA-14452</c>），且 ODP.NET 不接受一次发两条语句，
        /// 所以拆成 TRUNCATE → DROP 两次。
        /// </para>
        /// </summary>
        private static void DropExternally(DbEngine engine, WaahDBLContext db, TempTable<VerifyRow> hot)
        {
            if (engine == DbEngine.Oracle)
            {
                string tableRef = RealDbTargets.Quote(engine, hot.MappedName);
                db.Ado.ExecuteSql("TRUNCATE TABLE " + tableRef);
                db.Ado.ExecuteSql("DROP TABLE " + tableRef);
                return;
            }

            db.Ado.ExecuteSql(DropTempTableSql(engine, hot.MappedName));
        }

        /// <summary>按方言拼「删掉这张临时表」的 SQL（必须钉在临时表命名空间上，别误删实体表）。</summary>
        private static string DropTempTableSql(DbEngine engine, string mappedName)
        {
            switch (engine)
            {
                case DbEngine.MySql:
                    // MySQL 的临时表带库名（连接无默认库）。
                    return "DROP TEMPORARY TABLE IF EXISTS `waahdbltest`." + RealDbTargets.Quote(engine, mappedName);

                case DbEngine.PostgreSql:
                    return "DROP TABLE IF EXISTS pg_temp." + RealDbTargets.Quote(engine, mappedName);

                case DbEngine.Sqlite:
                    return "DROP TABLE IF EXISTS temp." + RealDbTargets.Quote(engine, mappedName);

                default:
                    return "DROP TABLE " + RealDbTargets.Quote(engine, mappedName);
            }
        }
    }
}
