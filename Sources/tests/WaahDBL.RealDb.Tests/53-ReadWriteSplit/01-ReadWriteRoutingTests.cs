using System;
using System.Collections.Generic;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.Providers.Sqlite;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.ReadWriteSplit
{
    /// <summary>
    /// <b>读写分离路由</b>（D288）—— 用 <c>ConnectionFactory</c> 拦截验证"这条语句走了哪条连接串"。
    /// <para>
    /// <b>为什么用拦截而不是"两个真库"</b>：路由决策是"选哪条连接串"，与"库里有什么数据"无关。
    /// 拦截 <c>ConnectionFactory</c> 拿到的是<b>路由选出的原始串</b>（驱动还没解析/规范化），
    /// 所以断言是确定性的 —— 不依赖驱动的连接串重写、不依赖 SQLite 的大小写规则、
    /// 也不需要第二份数据。
    /// </para>
    /// <para>
    /// <b>为什么两个标记串都返回同一个库</b>：主从指向同一份数据，SQL 才跑得通（建表、插入、查询）。
    /// 我们要验的是"走了哪条串"，不是"数据从哪来"（后者需要两个数据不同的库，见 P31 的分层）。
    /// </para>
    /// </summary>
    /// <summary>路由测试专用实体（不依赖 RealDbScratch 的 schema 前缀）。</summary>
    [Table("rw_probe")]
    public class RwProbe
    {
        public int Id { get; set; }

        public string Name { get; set; }
    }

    public class ReadWriteRoutingTests
    {
        private const string PrimaryMarker = "primary-marker";
        private const string ReplicaMarker = "replica-marker";

        /// <summary>内存共享库（同一进程内多条连接共享同一份数据）。</summary>
        private const string SharedMemoryCs = "Data Source=file:rwsplit_test?mode=memory&cache=shared";

        private static int CountOpens(List<string> opened, string marker)
        {
            int n = 0;
            for (int i = 0; i < opened.Count; i++)
            {
                if (string.Equals(opened[i], marker, StringComparison.Ordinal))
                {
                    n++;
                }
            }

            return n;
        }

        private static WaahDBLOptions BuildOptions(Action<string> onOpen)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = PrimaryMarker;
            options.ReadConnectionString = ReplicaMarker;
            options.ConnectionFactory = delegate (string cs)
            {
                onOpen(cs);
                return new SqliteConnection(SharedMemoryCs);
            };
            return options;
        }

        [Fact]
        public void 无事务的读走从库_写走主库()
        {
            List<string> opened = new List<string>();

            using (WaahDBLContext db = new WaahDBLContext(BuildOptions(opened.Add)))
            {
                // 建表 + 插入（写 → 主库）
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)");
                db.Ado.ExecuteSql("INSERT INTO rw_probe (id, name) VALUES (1, 'a')");

                int readsBefore = CountOpens(opened, ReplicaMarker);

                // 读 → 从库（ToList 走 ExecuteReader → Read）
                List<RwProbe> rows = db.From<RwProbe>("p").ToList();

                Assert.Single(rows);
                Assert.True(CountOpens(opened, ReplicaMarker) > readsBefore,
                    "ToList 没有打开从库连接。已打开：" + string.Join(",", opened));
            }
        }

        [Fact]
        public void 读连接串为空时全部走主库()
        {
            List<string> opened = new List<string>();

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = PrimaryMarker;
            options.ReadConnectionString = string.Empty;   // ★ 空串 = 不启用
            options.ConnectionFactory = delegate (string cs)
            {
                opened.Add(cs);
                return new SqliteConnection(SharedMemoryCs);
            };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.Ado.ExecuteSql("CREATE TABLE IF NOT EXISTS rw_probe (id INTEGER PRIMARY KEY, name TEXT)", null);
            }

            // 所有连接都是主库标记
            Assert.All(opened, cs => Assert.Equal(PrimaryMarker, cs));
        }

        [Fact]
        public void 从库连接失败时降级主库()
        {
            List<string> opened = new List<string>();
            // 本用例独立一份内存库：rw_probe 表由本用例自己建，不依赖同class其他用例的执行顺序。
            const string fallbackDbCs = "Data Source=file:rwsplit_fallback?mode=memory&cache=shared";

            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new SqliteDialect();
            options.ConnectionString = PrimaryMarker;
            options.ReadConnectionString = ReplicaMarker;
            options.FallbackToPrimaryOnReadFailure = true;   // 默认值，显式写出
            options.ConnectionFactory = delegate (string cs)
            {
                opened.Add(cs);

                if (cs == ReplicaMarker)
                {
                    throw new InvalidOperationException("模拟从库不可用");
                }

                return new SqliteConnection(fallbackDbCs);
            };

            using (WaahDBLContext db = new WaahDBLContext(options))
            {
                db.Ado.ExecuteSql("CREATE TABLE rw_probe (id INTEGER PRIMARY KEY, name TEXT)");

                // 读 → 从库失败 → 降级主库 → 不抛
                List<RwProbe> rows = db.From<RwProbe>("p").ToList();
                Assert.Empty(rows);
            }

            // 主库至少被打开过（建表 + 降级后的读）
            Assert.Contains(PrimaryMarker, opened);
        }

    }
}
