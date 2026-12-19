using System;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Truncate
{
    /// <summary>
    /// <b>§5.7 TRUNCATE 冒烟测试</b> —— 在真库上验证「表真的被清空、自增按方言重置」。
    /// <para>
    /// 与 DML 用例共用串行集合（同名的 <see cref="ScratchCollection"/>），因为它碰的是
    /// 另一张共享临时表 <c>smoke_truncate</c>，并行会互相拆台。
    /// </para>
    /// <para>
    /// <b>边界</b>：只碰 <c>waahdbltest.smoke_truncate</c> 这一张自建表，建表前先确保存在、用完再 DROP，
    /// 绝不碰 AdventureWorks 的业务表（<c>person.person</c> 等）。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class TruncateTests
    {
        /// <summary>§5.7 基本清空：灌 2 行 → TRUNCATE → 表空。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 清空_灌两行后Truncate_表变空(DbEngine engine)
        {
            if (engine == DbEngine.Sqlite)
            {
                // SQLite 没有 TRUNCATE 语句，db.Truncate 在构建期就抛 NotSupportedException ——
                // 这条正向「清空」语义在 SQLite 上不存在，否决行为已由 Sqlite_Truncate_抛NotSupported 覆盖。
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbTruncateScratch.EnsureExists(engine, db);
                try
                {
                    Seed(db, "a");
                    Seed(db, "b");
                    Assert.Equal(2L, db.From<TruncateScratch>().Count());

                    db.Truncate<TruncateScratch>();

                    Assert.Equal(0L, db.From<TruncateScratch>().Count());
                }
                finally
                {
                    RealDbTruncateScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// <b><c>TruncateAsync</c> 与同步版等价</b>（2026-11-10 覆盖审计补齐）。
        /// <para>
        /// 审计时发现 <c>TruncateAsync</c> <b>零测试引用</b> —— 同步版有四条用例，异步版一条也没有。
        /// 异步孪生最容易出的错是「只搬了调用、没搬能力位守卫」（同步版拦住了 SQLite，
        /// 异步版漏拦就会把 <c>TRUNCATE</c> 发给不支持的库）。这里除了正向清空，
        /// 还额外钉住 <b>SQLite 上的异步路径同样在构建期被拒</b>。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async System.Threading.Tasks.Task 清空_TruncateAsync_与同步版等价(DbEngine engine)
        {
            if (engine == DbEngine.Sqlite)
            {
                // SQLite 没有 TRUNCATE：异步版必须同样在构建期抛，而不是把语句发给库。
                using (WaahDBLContext sqliteDb = RealDbTargets.CreateContext(DbEngine.Sqlite))
                {
                    RealDbTruncateScratch.EnsureExists(engine, sqliteDb);
                    try
                    {
                        await Assert.ThrowsAsync<NotSupportedException>(
                            async delegate { await sqliteDb.TruncateAsync<TruncateScratch>(); });
                    }
                    finally
                    {
                        RealDbTruncateScratch.Drop(engine, sqliteDb);
                    }
                }

                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbTruncateScratch.EnsureExists(engine, db);
                try
                {
                    Seed(db, "a");
                    Seed(db, "b");
                    Assert.Equal(2L, db.From<TruncateScratch>().Count());

                    await db.TruncateAsync<TruncateScratch>();

                    Assert.Equal(0L, db.From<TruncateScratch>().Count());
                }
                finally
                {
                    RealDbTruncateScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// §5.7 自增重置（SQL Server / MySQL，DialectDefault 下原生重置）：
        /// 清空后再插一行，新行的 id 应从 1 重新开始。
        /// <para>
        /// PostgreSQL / Oracle 的 DialectDefault <b>不</b>重置，故本用例只在这两家成立时执行。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 自增重置_SqlServerMySql_清空后新行id回到1(DbEngine engine)
        {
            if (engine != DbEngine.SqlServer && engine != DbEngine.MySql)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbTruncateScratch.EnsureExists(engine, db);
                try
                {
                    Seed(db, "a");
                    Seed(db, "b");

                    db.Truncate<TruncateScratch>();

                    Seed(db, "c");
                    int newId = db.From<TruncateScratch>()
                        .Where(x => x.Name == "c")
                        .Select(x => x.Id)
                        .First();

                    Assert.Equal(1, newId);
                }
                finally
                {
                    RealDbTruncateScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>
        /// §5.7 自增重置（PostgreSQL，显式 Restart）：<c>RESTART IDENTITY</c> 使序列回到 1。
        /// <para>
        /// PostgreSQL 的 DialectDefault 保留自增，只有显式 <see cref="IdentityReset.Restart"/>
        /// 才追加 <c>RESTART IDENTITY</c>。本用例锁定这条分支。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.PostgreSql)]
        public void 自增重置_Pg_Restart_清空后新行id回到1()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.PostgreSql))
            {
                RealDbTruncateScratch.EnsureExists(DbEngine.PostgreSql, db);
                try
                {
                    Seed(db, "a");
                    Seed(db, "b");

                    db.Truncate<TruncateScratch>(IdentityReset.Restart);

                    Seed(db, "c");
                    int newId = db.From<TruncateScratch>()
                        .Where(x => x.Name == "c")
                        .Select(x => x.Id)
                        .First();

                    Assert.Equal(1, newId);
                }
                finally
                {
                    RealDbTruncateScratch.Drop(DbEngine.PostgreSql, db);
                }
            }
        }

        /// <summary>§5.7 事务陷阱（MySQL / Oracle）：TRUNCATE 是 DDL，事务内调用抛 <c>InvalidOperationException</c>。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事务内_MySqlOracle_抛InvalidOperation(DbEngine engine)
        {
            if (engine != DbEngine.MySql && engine != DbEngine.Oracle)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbTruncateScratch.EnsureExists(engine, db);
                try
                {
                    using (db.BeginTransaction())
                    {
                        Assert.Throws<InvalidOperationException>(() => db.Truncate<TruncateScratch>());
                    }
                }
                finally
                {
                    RealDbTruncateScratch.Drop(engine, db);
                }
            }
        }

        /// <summary>§5.7 SQLite 否决：无 TRUNCATE 语句，构建期抛 <c>NotSupportedException</c>（无需建表，守卫先行）。</summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void Sqlite_Truncate_抛NotSupported()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.Sqlite))
            {
                var ex = Assert.Throws<NotSupportedException>(() => db.Truncate<TruncateScratch>());
                Assert.Equal("TRUNCATE", ex.Feature);
            }
        }

        private static void Seed(WaahDBLContext db, string name)
        {
            db.InsertInto<TruncateScratch>()
                .Columns(x => new { x.Name, x.Qty })
                .Values(new TruncateScratch { Name = name, Qty = 1.00m })
                .Execute();
        }
    }
}
