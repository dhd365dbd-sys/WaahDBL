using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using WaahDBL;
using WaahDBL.Providers.Sqlite;
using WaahDBL.Routing;
using Xunit;

namespace WaahDBL.RealDb.Tests.ReadWriteSplit
{
    /// <summary>
    /// <b>「语句涉及临时表」必须传播到每一条执行出口</b>（P38）。
    /// <para>
    /// <b>缺陷形态</b>：<c>requirePrimary</c> 靠各个 builder 自己把临时表标志带到
    /// <c>CreateCommand</c>。带的地方 19 处，漏的地方 4 处：
    /// </para>
    /// <list type="number">
    /// <item><c>Any()</c> / <c>AnyAsync()</c>（ExistsProbe 只搬 From/Where/… ，锁和临时表标志都没搬）</item>
    /// <item>流式读 <c>Stream()</c> / <c>StreamAsync()</c>（QueryStream.Read 的签名里没有这一位）</item>
    /// <item>派生表 / 横向连接（<c>WithSubQuery</c> / <c>WithApply</c> / <c>LeftJoinSub</c>）——
    /// 内层子查询读临时表，外层 From 是普通表 ⇒ 外层看到的标志是 false</item>
    /// <item><c>WHERE</c> 里的 <c>IN</c> / <c>EXISTS</c> 子查询、以及 <b>CTE 体内</b>引用临时表
    /// —— <c>_isTempSource</c> 只在构造函数看顶层表位</item>
    /// </list>
    /// <para>
    /// <b>后果</b>：探测语句被路由到副本。副本会话上没有这张临时表 ⇒
    /// SQL Server / PG 报「对象不存在」；<b>MySQL 撞名时会静默读到另一会话的数据</b>；
    /// 而 <c>EXISTS</c> 的布尔结果错得毫无痕迹。
    /// </para>
    /// </summary>
    public class TempSourcePropagationTests
    {
        private const string SharedMemoryCs = "Data Source=file:tempsrc_propagation?mode=memory&cache=shared";

        private static WaahDBLOptions BuildOptions(List<string> opened)
        {
            FactoryPolicy policy = new FactoryPolicy();
            policy.Define(new WriteCluster("A", "A-writer",
                new NamedConnection("A从1", "A-r1"),
                new NamedConnection("A从2", "A-r2")));

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = "fallback-primary";
            options.RoutingPolicy = policy;
            options.ConnectionFactory = delegate(string cs)
            {
                opened.Add(cs);
                return new SqliteConnection(SharedMemoryCs);
            };
            return options;
        }

        private static WaahDBLContext CreateContext()
        {
            WaahDBLContext db = new WaahDBLContext(BuildOptions(new List<string>()));
            db.SetRoute(new FactoryScope { Factory = "A" });
            return db;
        }

        private static void Seed(WaahDBLContext db, TempTable<RwProbe> tmp)
        {
            db.InsertInto<RwProbe>(tmp.Slot).Values(new RwProbe { Id = 1, Name = "a" }).Execute();
            db.InsertInto<RwProbe>(tmp.Slot).Values(new RwProbe { Id = 2, Name = "b" }).Execute();
        }

        /// <summary>
        /// 造一张<b>普通表</b>（派生表 / WHERE 子查询那两条要用它当外层源）。
        /// <para>它必须真实存在，否则用例会因「外层表不存在」而红，掩盖掉要测的路由问题。</para>
        /// </summary>
        private static void CreateOuterTable(WaahDBLContext db)
        {
            db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (\"Id\" INTEGER NOT NULL PRIMARY KEY, \"Name\" TEXT)");
            db.Ado.ExecuteSql("DELETE FROM rw_probe");
            db.Ado.ExecuteSql("INSERT INTO rw_probe (\"Id\", \"Name\") VALUES (1, 'a'), (2, 'b')");
        }

        /// <summary>读完立刻看 <see cref="WaahDBLContext.LastTargetName"/>：主库名为 <c>A·写</c>。</summary>
        private static void AssertPrimary(WaahDBLContext db, string what)
        {
            Assert.True(
                string.Equals(db.LastTargetName, "A·写", StringComparison.Ordinal),
                what + " 走了「" + db.LastTargetName + "」而不是主库 —— 临时表只存在于会话连接上。");
        }

        /// <summary><b>① <c>Any()</c></b>：存在性探测同样要读临时表。</summary>
        [Fact]
        public void Any_临时表源_走主库()
        {
            using (WaahDBLContext db = CreateContext())
            using (TempTable<RwProbe> tmp = db.TempTable<RwProbe>().Create())
            {
                Seed(db, tmp);

                bool any = db.From<RwProbe>(tmp.Slot).Where(x => x.Id == 1).Any();

                Assert.True(any);
                AssertPrimary(db, "Any()");
            }
        }

        /// <summary><b>① <c>AnyAsync()</c></b>：同一处的异步出口（只改一个出口＝没改）。</summary>
        [Fact]
        public async Task AnyAsync_临时表源_走主库()
        {
            using (WaahDBLContext db = CreateContext())
            using (TempTable<RwProbe> tmp = db.TempTable<RwProbe>().Create())
            {
                Seed(db, tmp);

                bool any = await db.From<RwProbe>(tmp.Slot).Where(x => x.Id == 1).AnyAsync();

                Assert.True(any);
                AssertPrimary(db, "AnyAsync()");
            }
        }

        /// <summary><b>② 流式读（同步）</b>：<c>Stream()</c> 与 <c>ToList()</c> 是两条命令出口。</summary>
        [Fact]
        public void Stream_临时表源_走主库()
        {
            using (WaahDBLContext db = CreateContext())
            using (TempTable<RwProbe> tmp = db.TempTable<RwProbe>().Create())
            {
                Seed(db, tmp);

                int count = 0;
                foreach (RwProbe row in db.From<RwProbe>(tmp.Slot)
                    .Select(x => x)
                    .OrderBy<RwProbe>(x => new object[] { x.Id })
                    .Stream())
                {
                    count++;
                }

                Assert.Equal(2, count);
                AssertPrimary(db, "Stream()");
            }
        }

        /// <summary><b>② 流式读（异步）</b>：<c>StreamAsync()</c> 内部同样建命令。</summary>
        [Fact]
        public async Task StreamAsync_临时表源_走主库()
        {
            using (WaahDBLContext db = CreateContext())
            using (TempTable<RwProbe> tmp = db.TempTable<RwProbe>().Create())
            {
                Seed(db, tmp);

                IAsyncEnumerable<RwProbe> stream = db.From<RwProbe>(tmp.Slot)
                    .Select(x => x)
                    .OrderBy<RwProbe>(x => new object[] { x.Id })
                    .StreamAsync();

                int count = 0;

                // C# 6：手写展开 await foreach（与 AsyncStreamReadTests 同一写法）
                IAsyncEnumerator<RwProbe> enumerator = stream.GetAsyncEnumerator(default(CancellationToken));

                try
                {
                    while (await enumerator.MoveNextAsync())
                    {
                        count++;
                    }
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }

                Assert.Equal(2, count);
                AssertPrimary(db, "StreamAsync()");
            }
        }

        /// <summary>
        /// <b>不能被「有临时表活着」这件事误伤</b>：普通表查询仍走副本。
        /// <para>
        /// 这是扫描方案的<b>反向守卫</b> —— 判定写成「只要存在临时表就全走主库」也能让上面 7 条通过，
        /// 但那等于把读写分离废掉（副本从此只服务建过临时表的连接）。
        /// </para>
        /// </summary>
        [Fact]
        public void 普通表查询_仍走副本_不被临时表登记误伤()
        {
            using (WaahDBLContext db = CreateContext())
            using (TempTable<RwProbe> tmp = db.TempTable<RwProbe>().Create())
            {
                CreateOuterTable(db);
                Seed(db, tmp);

                List<RwProbe> rows = db.From<RwProbe>("o").ToList();

                Assert.Equal(2, rows.Count);
                Assert.True(
                    !string.Equals(db.LastTargetName, "A·写", StringComparison.Ordinal),
                    "普通表查询应该走副本，实际走了「" + db.LastTargetName + "」。");
            }
        }

        /// <summary>
        /// <b>临时表释放后不再钉主库</b>：<c>Drop()</c> 会从登记册移除，
        /// 同名查询落回业务表（MySQL / PG / SQLite 上临时表本来就是<b>遮蔽</b>同名实体表的）。
        /// </summary>
        [Fact]
        public void 临时表释放后_同名查询不再钉主库()
        {
            using (WaahDBLContext db = CreateContext())
            {
                CreateOuterTable(db);

                TempTable<RwProbe> tmp = db.TempTable<RwProbe>().Create();
                string mapped = tmp.MappedName;
                Seed(db, tmp);
                tmp.Drop();

                // 释放后登记册里没有它了 → 普通读走副本。
                List<RwProbe> rows = db.From<RwProbe>("o").ToList();

                Assert.Equal(2, rows.Count);
                Assert.True(
                    !string.Equals(db.LastTargetName, "A·写", StringComparison.Ordinal),
                    "已释放的 " + mapped + " 不该再把读钉在主库，实际走了「" + db.LastTargetName + "」。");
            }
        }

        /// <summary>
        /// <b>③ 派生表（JOIN 右侧子查询）</b>：外层 From 是普通表、只有内层读临时表 ——
        /// 顶层标志恒 false，必须能传播。
        /// </summary>
        [Fact]
        public void LeftJoinSub_内层引用临时表_走主库()
        {
            using (WaahDBLContext db = CreateContext())
            using (TempTable<RwProbe> tmp = db.TempTable<RwProbe>().Create())
            {
                CreateOuterTable(db);
                Seed(db, tmp);

                IProjection<RwProbe> sub = db.From<RwProbe>(tmp.Slot)
                    .Select(x => new RwProbe { Id = x.Id, Name = x.Name });

                List<int> ids = db.From<RwProbe>("o")
                    .LeftJoinSub(sub, "t", (o, t) => o.Id == t.Id)
                    .Select((o, t) => new { o.Id })
                    .ToList()
                    .ConvertAll(x => x.Id);

                AssertPrimary(db, "LeftJoinSub（内层读临时表）");
            }
        }

        /// <summary>
        /// <b>④ WHERE 里的 EXISTS 子查询</b>引用了临时表：外层查询是普通表，
        /// <c>_isTempSource</c> 看不到子查询内部。
        /// </summary>
        [Fact]
        public void Where里的Exists子查询引用临时表_走主库()
        {
            using (WaahDBLContext db = CreateContext())
            using (TempTable<RwProbe> tmp = db.TempTable<RwProbe>().Create())
            {
                CreateOuterTable(db);
                Seed(db, tmp);

                List<RwProbe> rows = db.From<RwProbe>("o")
                    .Where(o => db.From<RwProbe>(tmp.Slot).Where(t => t.Id == o.Id).Any())
                    .ToList();

                AssertPrimary(db, "WHERE EXISTS（内层读临时表）");
            }
        }

        /// <summary>
        /// <b>④ CTE 体内引用临时表</b>：外层 From 是 <c>ctes["c"]</c>（CTE 表位的
        /// <c>IsTemp</c> 恒为 false），整条语句只有 CTE 体知道有临时表。
        /// </summary>
        [Fact]
        public void Cte体引用临时表_走主库()
        {
            using (WaahDBLContext db = CreateContext())
            using (TempTable<RwProbe> tmp = db.TempTable<RwProbe>().Create())
            {
                Seed(db, tmp);

                CteSet<RwProbe, RwProbe> ctes = db.Ctes<RwProbe, RwProbe>("c", "unused");
                ctes["c"].Body = db.From<RwProbe>(tmp.Slot)
                    .Select<RwProbe, RwProbe>(x => new RwProbe { Id = x.Id, Name = x.Name });

                List<RwProbe> rows = db.From<RwProbe>(ctes["c", "x"]).ToList();

                AssertPrimary(db, "CTE 体（内层读临时表）");
            }
        }
    }
}
