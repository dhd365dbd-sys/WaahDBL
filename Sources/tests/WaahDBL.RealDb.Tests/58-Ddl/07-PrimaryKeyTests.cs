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
    /// <b>D372：事后增删主键 —— 四引擎真库验证</b>（SQLite 构建期否决，另有用例钉住）。
    /// <para>
    /// <b>为什么必须跑真库</b>：加主键在渲染层只是一句 <c>ALTER TABLE … ADD CONSTRAINT</c>，
    /// 但「主键真的生效了」只有<b>插一条重复值被拒</b>才能证明；同理「删掉了」只有
    /// <b>重复值又能插进去</b>才能证明。渲染对 ≠ 生效。
    /// </para>
    /// <para>
    /// <b>约束名要对得上</b>：SQL Server / PostgreSQL / Oracle 按名删，所以本文件的
    /// 「删」都复用「加」时给的名字 —— 那本身就是一条断言（名字没落库就会报「约束不存在」）。
    /// MySQL 的 <c>DROP PRIMARY KEY</c> 不看名字，所以它这一格只证明「删得掉」。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class PrimaryKeyTests
    {
        private const string TableName = "smoke_pk";

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事后加主键_重复插入被拒绝_删除后又能插(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable(false));

                    // 先证明「加之前确实没有主键」：同一 id 插两次都成功。
                    Insert(db, 1, "a");
                    Insert(db, 1, "b");

                    // 但这两行重复值会让 ADD PRIMARY KEY 本身失败（真实库行为，见下一条用例）——
                    //   所以先把重复行删掉，只留下「确实没有主键」这个结论。
                    db.Delete<PkScratch>().Where(x => x.Code == "b").Execute();

                    if (engine == DbEngine.Sqlite)
                    {
                        AssertSqliteRefuses(db);
                        return;
                    }

                    db.Ddl.AddPrimaryKey(TableName, new string[] { "id" }, "PK_SMOKE_PK", RealDbTargets.TestSchema);

                    // 主键真的生效：重复 id 必须被数据库拒绝。
                    Assert.ThrowsAny<Exception>(delegate { Insert(db, 1, "c"); });

                    // 按同一个名字删掉 —— 名字对不上这里就会报「约束不存在」。
                    db.Ddl.DropPrimaryKey(TableName, "PK_SMOKE_PK", RealDbTargets.TestSchema);

                    // 删掉之后又能插重复值（这是「真的删了」的唯一证据）。
                    Insert(db, 1, "d");
                    Assert.Equal(2L, db.From<PkScratch>().Count());
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>
        /// 不给约束名时默认 <c>PK_&lt;表名&gt;</c>：加与删都用默认值，能删掉就说明两边同一口径。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 默认约束名_加删用同一个PK_表名(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable(false));
                    Insert(db, 1, "a");

                    if (engine == DbEngine.Sqlite)
                    {
                        AssertSqliteRefuses(db);
                        return;
                    }

                    db.Ddl.AddPrimaryKey(TableName, new string[] { "id" }, null, RealDbTargets.TestSchema);
                    Assert.ThrowsAny<Exception>(delegate { Insert(db, 1, "b"); });

                    db.Ddl.DropPrimaryKey(TableName, null, RealDbTargets.TestSchema);
                    Insert(db, 1, "b");
                    Assert.Equal(2L, db.From<PkScratch>().Count());
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>
        /// 实体快捷：列取 <c>[Column(IsPrimary = true)]</c> 的那些，不需要手写列清单。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 实体快捷加主键_取IsPrimary列(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable(false));
                    Insert(db, 7, "a");

                    if (engine == DbEngine.Sqlite)
                    {
                        AssertSqliteRefuses(db);
                        return;
                    }

                    db.Ddl.AddPrimaryKey<PkScratch>("PK_SMOKE_ENTITY");
                    Assert.ThrowsAny<Exception>(delegate { Insert(db, 7, "b"); });
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>
        /// 表已经有主键时再加一个：<b>本库不预检</b>（要读目录才知道），交给数据库报错。
        /// 这条用例把「不预检」这个决定钉在真库上 —— 它必须是「数据库报错」，不是「本库静默放过」。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 表已有主键_再加一个由数据库报错(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    // 建表时已经带主键（id）。
                    db.Ddl.CreateTable(BuildTable(true));

                    if (engine == DbEngine.Sqlite)
                    {
                        AssertSqliteRefuses(db);
                        return;
                    }

                    Assert.ThrowsAny<Exception>(
                        delegate { db.Ddl.AddPrimaryKey(TableName, new string[] { "code" }, null, RealDbTargets.TestSchema); });
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>异步与同步结果一致（D372 的增删各有一个 Async 版本）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public async Task 异步增删主键_与同步一致(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable(false));
                    Insert(db, 1, "a");

                    if (engine == DbEngine.Sqlite)
                    {
                        AssertSqliteRefuses(db);
                        return;
                    }

                    await db.Ddl.AddPrimaryKeyAsync(
                        TableName, new string[] { "id" }, "PK_SMOKE_ASYNC", RealDbTargets.TestSchema)
                        .ConfigureAwait(false);

                    await Assert.ThrowsAnyAsync<Exception>(delegate
                    {
                        return db.InsertInto<PkScratch>()
                            .Columns(x => new { x.Id, x.Code })
                            .Values(new PkScratch { Id = 1, Code = "b" })
                            .ExecuteAsync();
                    }).ConfigureAwait(false);

                    await db.Ddl.DropPrimaryKeyAsync(
                        TableName, "PK_SMOKE_ASYNC", RealDbTargets.TestSchema).ConfigureAwait(false);

                    await db.InsertInto<PkScratch>()
                        .Columns(x => new { x.Id, x.Code })
                        .Values(new PkScratch { Id = 1, Code = "b" })
                        .ExecuteAsync()
                        .ConfigureAwait(false);

                    Assert.Equal(2L, await db.From<PkScratch>().CountAsync().ConfigureAwait(false));
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        // ───────────────────────── 辅助 ─────────────────────────

        /// <summary>
        /// SQLite 必须<b>构建期</b>拒绝（不是执行期）：能力位 <c>AltersConstraints = false</c>，
        /// 报文特征码 <c>DDL.CONSTRAINT</c>。
        /// </summary>
        private static void AssertSqliteRefuses(WaahDBLContext db)
        {
            WaahDBL.NotSupportedException added = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { db.Ddl.AddPrimaryKey(TableName, new string[] { "id" }, null, RealDbTargets.TestSchema); });
            Assert.Equal("DDL.CONSTRAINT", added.Feature);

            WaahDBL.NotSupportedException dropped = Assert.Throws<WaahDBL.NotSupportedException>(
                delegate { db.Ddl.DropPrimaryKey(TableName, null, RealDbTargets.TestSchema); });
            Assert.Equal("DDL.CONSTRAINT", dropped.Feature);
        }

        private static void Insert(WaahDBLContext db, int id, string code)
        {
            db.InsertInto<PkScratch>()
                .Columns(x => new { x.Id, x.Code })
                .Values(new PkScratch { Id = id, Code = code })
                .Execute();
        }

        private static DdlTable BuildTable(bool withPrimaryKey)
        {
            DdlTable table = new DdlTable();
            table.Name = TableName;
            table.Schema = RealDbTargets.TestSchema;

            DdlColumn id = new DdlColumn();
            id.Name = "id";
            id.ClrType = typeof(int);
            id.IsNullable = false;
            id.IsPrimary = withPrimaryKey;
            table.Columns.Add(id);

            DdlColumn code = new DdlColumn();
            code.Name = "code";
            code.ClrType = typeof(string);
            code.Length = 20;
            code.IsNullable = false;
            table.Columns.Add(code);

            return table;
        }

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
            db.Ado.ExecuteSql(
                "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"" + physicalName + "\"';"
                + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;");
        }
    }

    /// <summary>
    /// 事后加主键的真库实体（与 <c>smoke_pk</c> 对应）。
    /// <para>
    /// <b>Id 标了 <c>IsPrimary</c> 却不建在表上</b>：实体元数据只用于
    /// 「实体快捷该取哪几列」这条路径；表上有没有主键由 <see cref="PrimaryKeyTests"/> 自己决定。
    /// 插入走显式列清单，因此这个标记不影响写入。
    /// </para>
    /// </summary>
    [Table("smoke_pk", Schema = RealDbTargets.TestSchema)]
    public class PkScratch
    {
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "code", Length = 20)]
        public string Code { get; set; }
    }
}
