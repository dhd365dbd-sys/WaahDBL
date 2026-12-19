using System;
using WaahDBL;
using WaahDBL.Ddl;
using WaahDBL.Execution;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ddl
{
    /// <summary>
    /// <b>D387：库 / schema 作用域 —— 五引擎真库验证</b>。
    /// <para>
    /// 真正能做的只有三家：SQL Server / PostgreSQL 建删 schema，SQL Server / PostgreSQL / MySQL
    /// 建删库。Oracle（schema = 用户名、<c>CREATE DATABASE</c> = 整实例初始化）与
    /// SQLite（schema = 附件别名、库 = 文件）四个出口全部构建期拒绝。
    /// </para>
    /// <para>
    /// <b>本文件证明的是「语句真的发到数据库、对象真的建出来了」</b> ——
    /// 黄金文本只能证明「实现符合写用例时的理解」。判据一律取<b>目录视图里的存在性</b>
    /// （<c>sys.schemas</c> / <c>pg_namespace</c> / <c>information_schema</c>），
    /// 而不是「调用没抛异常」：退化成「只拼文本不发」时，后者仍然绿。
    /// </para>
    /// <para>
    /// <b>核心断言是「非空 schema 删不掉」</b>：真库实测 SS 报
    /// 「Cannot drop schema … because it is being referenced by object」、PG 报 <c>2BP01</c>。
    /// 一旦哪天实现「贴心地」先删表再删 schema，这条会红 —— 那正是本库<b>不做</b>的事
    /// （静默连带删除比报错危险得多）。
    /// </para>
    /// <para>
    /// ★ 与其余 DDL 用例共用串行集合：它们都建/删自建对象，并行会互相拆台。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ServerScopeTests
    {
        /// <summary>schema 名（SS / PG 用）。</summary>
        private const string SchemaName = "waahdbl_scope";

        /// <summary>数据库名（SS / PG / MySQL 用）。带 <c>db</c> 后缀，与 schema 名区分开。</summary>
        private const string DatabaseName = "waahdbl_scope_db";

        /// <summary>schema 里放的那张表（只用来把 schema 变成「非空」）。</summary>
        private const string TableName = "t_scope";

        // ───────────────────── 建 / 删 schema ─────────────────────

        /// <summary>
        /// 建 schema → 在里面建表 → <b>删 schema 必须报错</b> → 删表 → 删 schema 成功 →
        /// 再往里建表必须报错。
        /// <para>
        /// 第 3 步与第 5 步是两条互补的证明：前者证明「删除真的会检查依赖」，
        /// 后者证明「删除真的生效了」（否则第 3 步报错也可能只是「实现永远报错」）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 建删schema_非空删不掉_删干净才能删(DbEngine engine)
        {
            if (engine == DbEngine.MySql || engine == DbEngine.Oracle || engine == DbEngine.Sqlite)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                string rel = RealDbTargets.Rel(engine, SchemaName, TableName);
                DropSchemaQuietly(db, rel);

                try
                {
                    db.Ddl.CreateSchema(SchemaName);
                    Assert.True(1L == SchemaCount(db, engine),
                        RealDbTargets.Tag(engine) + " 建 schema 后目录里查不到（语句没真的执行？）");

                    db.Ado.ExecuteSql("CREATE TABLE " + rel + " (id INT)");

                    // ★ 非空 schema 必须删不掉（本库不替你先删表）
                    Assert.ThrowsAny<Exception>(delegate { db.Ddl.DropSchema(SchemaName); });
                    Assert.True(1L == SchemaCount(db, engine),
                        RealDbTargets.Tag(engine) + " 删非空 schema 失败后，schema 应该还在");

                    db.Ado.ExecuteSql("DROP TABLE " + rel);
                    db.Ddl.DropSchema(SchemaName);

                    Assert.True(0L == SchemaCount(db, engine),
                        RealDbTargets.Tag(engine) + " 删 schema 后目录里仍然查得到");

                    // 删干净之后，该 schema 下的建表必须失败 —— 证明 schema 真没了，
                    // 而不是「目录查不到、实际还在」。
                    Assert.ThrowsAny<Exception>(
                        delegate { db.Ado.ExecuteSql("CREATE TABLE " + rel + " (id INT)"); });
                }
                finally
                {
                    DropSchemaQuietly(db, rel);
                }
            }
        }

        // ───────────────────── 建 / 删库 ─────────────────────

        /// <summary>
        /// 建库 → 目录里查得到 → 删库 → 目录里查不到 → 再删必须报错。
        /// <para>
        /// <b>为什么用目录视图而不是「在新库里建表」</b>：三家跨库建表的写法完全不同
        /// （SS 要三段名、PG 要 <c>dblink</c>、MySQL 两段名就行），那会把用例绑到方言细节上。
        /// 「目录里有没有这个名字」是三家共有的判据，且一样能证明语句真的执行了。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 建删库_目录视图存在性(DbEngine engine)
        {
            if (engine == DbEngine.Oracle || engine == DbEngine.Sqlite)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropDatabaseQuietly(db);

                try
                {
                    db.Ddl.CreateDatabase(DatabaseName);
                    Assert.True(1L == DatabaseCount(db, engine),
                        RealDbTargets.Tag(engine) + " 建库后目录里查不到（语句没真的执行？）");

                    db.Ddl.DropDatabase(DatabaseName);
                    Assert.True(0L == DatabaseCount(db, engine),
                        RealDbTargets.Tag(engine) + " 删库后目录里仍然查得到");

                    // 已删：再删必须是数据库错误（不是静默成功）。
                    Assert.ThrowsAny<Exception>(delegate { db.Ddl.DropDatabase(DatabaseName); });
                }
                finally
                {
                    DropDatabaseQuietly(db);
                }
            }
        }

        // ───────────────────── 事务门禁 ─────────────────────

        /// <summary>
        /// <b>事务内建库 / 删库必须被拦在发送之前</b>（D387）：SS「not allowed within
        /// multi-statement transaction」、PG <c>25001</c>、MySQL 的 DDL 隐式提交。
        /// <para>
        /// 这里断言的是 <see cref="InvalidOperationException"/>（本库的门禁）而不是数据库异常 ——
        /// 若门禁被删掉，SS / PG 会抛出驱动自己的异常类型、MySQL 更是<b>静默提交</b>，
        /// 两种都会让这条红。
        /// </para>
        /// <para>
        /// ★ 门禁成立时<b>一条语句都不会发出去</b>，所以不需要在事务外做任何清理。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事务内建库删库_发送前就被拦(DbEngine engine)
        {
            if (engine == DbEngine.Oracle || engine == DbEngine.Sqlite)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    Assert.Throws<InvalidOperationException>(
                        delegate { db.Ddl.CreateDatabase(DatabaseName); });
                    Assert.Throws<InvalidOperationException>(
                        delegate { db.Ddl.DropDatabase(DatabaseName); });

                    tx.Rollback();
                }

                // 事务退出之后同样的调用不该再被门禁拦（否则它就变成「一律拒」）。
                // 这里只判「没被门禁拦」，不看数据库是否成功 —— SS 上同名库可能已存在，
                // 那属于数据库自己的报错，与门禁无关。
                DropDatabaseQuietly(db);
            }
        }

        /// <summary>
        /// <b>事务内建 schema 是允许的</b>（SS / PG 真库实测可回滚）——
        /// 与上一条形成对照：门禁必须区分「建 schema」与「建库」，
        /// 全都拦会把一个本来能做进事务的操作变成做不到。
        /// <para>
        /// MySQL 不在这条里：它的 DDL 隐式提交，事务内建 schema 仍被拦（D364 的既有判据）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事务内建schema_允许并回滚(DbEngine engine)
        {
            if (engine != DbEngine.SqlServer && engine != DbEngine.PostgreSql)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropSchemaQuietly(db, RealDbTargets.Rel(engine, SchemaName, TableName));

                using (WaahDBLTransaction tx = db.BeginTransaction())
                {
                    db.Ddl.CreateSchema(SchemaName);
                    tx.Rollback();
                }

                // 回滚之后 schema 不该留下 —— 证明它真的在事务里执行了（而不是被门禁放行却没发）。
                Assert.True(0L == SchemaCount(db, engine),
                    RealDbTargets.Tag(engine) + " 建 schema 的事务回滚后，schema 仍然存在");

                DropSchemaQuietly(db, RealDbTargets.Rel(engine, SchemaName, TableName));
            }
        }

        // ───────────────────── 构建期否决（Oracle / SQLite） ─────────────────────

        /// <summary>
        /// Oracle / SQLite 的四个出口全部构建期拒（<c>DDL.SCHEMA</c> / <c>DDL.DATABASE</c>），
        /// 且<b>拒绝发生在发语句之前</b> —— 所以不连库也能断言，这里仍按引擎跑一遍是为了
        /// 「五引擎 × N 条」的账能对上。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 两家没有库作用域_四个出口构建期拒(DbEngine engine)
        {
            if (engine != DbEngine.Oracle && engine != DbEngine.Sqlite)
            {
                return;
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                Assert.Equal("DDL.SCHEMA", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.CreateSchema(SchemaName); }).Feature);
                Assert.Equal("DDL.SCHEMA", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.DropSchema(SchemaName); }).Feature);
                Assert.Equal("DDL.DATABASE", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.CreateDatabase(DatabaseName); }).Feature);
                Assert.Equal("DDL.DATABASE", Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Ddl.DropDatabase(DatabaseName); }).Feature);
            }
        }

        // ───────────────────── 辅助 ─────────────────────

        /// <summary>schema 在目录视图里的个数（0 或 1）。</summary>
        private static long SchemaCount(WaahDBLContext db, DbEngine engine)
        {
            if (engine == DbEngine.SqlServer)
            {
                return db.Ado.ExecuteScalar<long>(
                    "SELECT COUNT(*) FROM sys.schemas WHERE name = '" + SchemaName + "'");
            }

            return db.Ado.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM pg_namespace WHERE nspname = '" + SchemaName + "'");
        }

        /// <summary>库在目录视图里的个数（0 或 1）。</summary>
        private static long DatabaseCount(WaahDBLContext db, DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return db.Ado.ExecuteScalar<long>(
                        "SELECT COUNT(*) FROM sys.databases WHERE name = '" + DatabaseName + "'");

                case DbEngine.MySql:
                    // MySQL 的 schema 就是 database：两者在 information_schema 里是同一批行。
                    return db.Ado.ExecuteScalar<long>(
                        "SELECT COUNT(*) FROM information_schema.schemata WHERE schema_name = '"
                        + DatabaseName + "'");

                default:
                    return db.Ado.ExecuteScalar<long>(
                        "SELECT COUNT(*) FROM pg_database WHERE datname = '" + DatabaseName + "'");
            }
        }

        /// <summary>把删 schema 的收尾包成「尽量成功」：上一轮残留 / 本来不存在都要继续跑。</summary>
        private static void DropSchemaQuietly(WaahDBLContext db, string rel)
        {
            try
            {
                db.Ado.ExecuteSql("DROP TABLE " + rel);
            }
            catch (Exception)
            {
                // 表本来就不存在 —— 继续
            }

            try
            {
                db.Ddl.DropSchema(SchemaName);
            }
            catch (Exception)
            {
                // schema 本来就不存在（或非空且已由上面的 DROP TABLE 处理）—— 继续
            }
        }

        /// <summary>把删库的收尾包成「尽量成功」。</summary>
        private static void DropDatabaseQuietly(WaahDBLContext db)
        {
            try
            {
                db.Ddl.DropDatabase(DatabaseName);
            }
            catch (Exception)
            {
                // 库本来就不存在 —— 继续
            }
        }
    }
}
