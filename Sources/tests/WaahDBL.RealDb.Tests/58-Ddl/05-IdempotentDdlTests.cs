using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Ddl;
using WaahDBL.Execution;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ddl
{
    /// <summary>
    /// <b>D370：五引擎幂等 DDL 与脚本门面真库验证</b>。
    /// <para>
    /// <b>为什么必须跑真库</b>：这批语句在五家上根本不是同一种东西 ——
    /// 原生 <c>IF NOT EXISTS</c>（PG / MySQL / SQLite）、<c>sys.indexes</c> 条件块（SQL Server）、
    /// 匿名块 <c>EXECUTE IMMEDIATE</c>（Oracle）、以及 MySQL 干脆没有。
    /// 渲染对不等于跑得通：Oracle 的 <c>SQLCODE</c> 判断、SQL Server 的 <c>OBJECT_ID</c> 解析、
    /// MySQL 的内联索引，只有真跑过才知道。
    /// </para>
    /// <para>
    /// 只碰 <c>waahdbltest.smoke_idem</c>（Oracle / SQLite 折叠为 <c>waahdbltest_smoke_idem</c>）；
    /// 入表前先幂等清理，finally 里删表。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class IdempotentDdlTests
    {
        private const string TableName = "smoke_idem";
        private const string IndexName = "ix_smoke_idem_name";

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 幂等删表_表不存在时也不报错(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);

                // 表本来就不存在 —— 这两次调用能跑完，本身就是断言。
                db.Ddl.DropTableIfExists<IdemScratch>();
                db.Ddl.DropTableIfExists<IdemScratch>();
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 幂等删表_表存在时真的删掉(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                db.Ddl.CreateTable<IdemScratch>();
                try
                {
                    db.Ddl.DropTableIfExists<IdemScratch>();
                    Assert.ThrowsAny<Exception>(delegate { db.From<IdemScratch>().Count(); });
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 幂等建表_重复调用不报错且不动已有数据(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTableIfNotExists<IdemScratch>();

                    db.InsertInto<IdemScratch>()
                        .Columns(x => new { x.Name })
                        .Values(new IdemScratch { Name = "a" })
                        .Execute();

                    // 第二次：表已存在 ⇒ 必须静默跳过，且不能把已有行冲掉（不是 DROP + CREATE）。
                    db.Ddl.CreateTableIfNotExists<IdemScratch>();

                    Assert.Equal(1L, db.From<IdemScratch>().Count());
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 幂等建索引_重复调用不报错_MySQL构建期拒绝(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                db.Ddl.CreateTable<IdemScratch>();
                try
                {
                    DdlIndex index = new DdlIndex();
                    index.Name = IndexName;
                    index.Columns.Add(new DdlIndexColumn { Name = "name" });

                    if (engine == DbEngine.MySql)
                    {
                        // MySQL 没有 CREATE INDEX IF NOT EXISTS，也没有匿名块 ⇒ 构建期否决。
                        WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.CreateIndexIfNotExists<IdemScratch>(index); });
                        Assert.Equal("DDL.INDEX", ex.Feature);
                        return;
                    }

                    db.Ddl.CreateIndexIfNotExists<IdemScratch>(index);
                    db.Ddl.CreateIndexIfNotExists<IdemScratch>(index);

                    // 索引真被建出来了才删得掉 —— 这比查元数据更直接地证明「不是空转」。
                    db.Ddl.DropIndex<IdemScratch>(IndexName);
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 脚本门面_只生成不执行_手工执行后表才存在(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                List<string> statements = new List<string>(db.Ddl.Script.CreateTable<IdemScratch>());
                try
                {
                    Assert.NotEmpty(statements);

                    // 只生成 ⇒ 库里不该有这张表。
                    Assert.ThrowsAny<Exception>(delegate { db.From<IdemScratch>().Count(); });

                    // 手工执行生成的脚本 ⇒ 表才出现。
                    for (int i = 0; i < statements.Count; i++)
                    {
                        db.Ado.ExecuteSql(statements[i]);
                    }

                    Assert.Equal(0L, db.From<IdemScratch>().Count());
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>生成路径不受事务门禁约束</b>（D370 的关键差异）：
        /// 生成文本不碰数据库，所以事务内照常可用；而真正执行的 DDL 在
        /// <c>DdlImplicitCommit = true</c> 的方言（MySQL / Oracle）上仍然被拒。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 脚本门面_事务内可生成_隐式提交方言的执行仍被拒(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                db.Ddl.CreateTable<IdemScratch>();
                try
                {
                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        // 生成：任何方言都能用。
                        Assert.Single(db.Ddl.Script.DropTableIfExists<IdemScratch>());

                        if (db.Dialect.Capabilities.DdlImplicitCommit)
                        {
                            Assert.Throws<InvalidOperationException>(
                                delegate { db.Ddl.DropTableIfExists<IdemScratch>(); });
                        }
                        else
                        {
                            // SQL Server / PostgreSQL / SQLite：DDL 受事务保护，允许执行。
                            db.Ddl.DropTableIfExists<IdemScratch>();
                        }
                    }
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 幂等_异步与同步一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    await db.Ddl.CreateTableIfNotExistsAsync<IdemScratch>();
                    await db.Ddl.CreateTableIfNotExistsAsync<IdemScratch>();

                    await db.Ddl.DropTableIfExistsAsync<IdemScratch>();
                    await db.Ddl.DropTableIfExistsAsync<IdemScratch>();

                    Assert.ThrowsAny<Exception>(delegate { db.From<IdemScratch>().Count(); });
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>
        /// 清理：折叠名与裸名各删一次，本身失败不抛（与 04-RenameCommentTests 同口径）。
        /// </summary>
        private static void DropIfExists(DbEngine engine, WaahDBLContext db)
        {
            if (engine == DbEngine.Oracle)
            {
                DropOracleTable(db, RealDbTargets.TestSchema + "_" + TableName);
                DropOracleTable(db, TableName);
                return;
            }

            if (engine == DbEngine.Sqlite)
            {
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, RealDbTargets.TestSchema + "_" + TableName));
                db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, TableName));
                return;
            }

            db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Rel(engine, RealDbTargets.TestSchema, TableName));
            db.Ado.ExecuteSql("DROP TABLE IF EXISTS " + RealDbTargets.Quote(engine, TableName));
        }

        private static void DropOracleTable(WaahDBLContext db, string physicalName)
        {
            // 加引号 + 原样小写：本库的 DDL 都走 QuoteIdentifier，Oracle 因此保留了小写对象名。
            db.Ado.ExecuteSql(
                "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"" + physicalName + "\"';"
                + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
        }
    }

    /// <summary>幂等 DDL 专用实体（与 <see cref="RealDbTargets.TestSchema"/> 下的 smoke_idem 对应）。</summary>
    [Table("smoke_idem", Schema = RealDbTargets.TestSchema)]
    public class IdemScratch
    {
        [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        [Column(Name = "name", Length = 50)]
        public string Name { get; set; }
    }
}
