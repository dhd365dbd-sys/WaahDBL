using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Ddl;
using WaahDBL.Execution;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Ddl
{
    /// <summary>
    /// <b>D371：列级 CHECK / 自定义主键名 / 自增种子与步长 —— 五引擎真库验证</b>。
    /// <para>
    /// <b>为什么必须跑真库</b>：这三样在渲染层都是「拼进去的一段文本」，
    /// 渲染对不等于数据库接受 —— CHECK 的条件表达式要不要引用符、主键名上限、
    /// 自增种子的生效时机，只有真建表才暴露。
    /// </para>
    /// <para>
    /// <b>CHECK 表达式的引用符由调用方负责</b>（见 <see cref="DdlColumn.Check"/> 的注释）：
    /// 本库的列名一律经 <c>QuoteIdentifier</c>，Oracle 因此保留小写 <c>"qty"</c>；
    /// 表达式里写不带引号的 <c>qty</c> 会被 Oracle 折成大写而找不到列（ORA-00904）。
    /// 本文件的 <c>CheckExpr</c> 就是这条事实的现场证据。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class ColumnConstraintTests
    {
        private const string TableName = "smoke_constraint";

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 列级CHECK_违反条件时插入被拒绝(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    db.Ddl.CreateTable(BuildTable(engine));

                    // 满足条件：5 > 0，能进。
                    db.InsertInto<ConstraintScratch>()
                        .Columns(x => new { x.Qty })
                        .Values(new ConstraintScratch { Qty = 5 })
                        .Execute();

                    // 违反条件：0 > 0 为假 ⇒ 数据库必须拒绝。这条断言是「CHECK 真的建出来了」的唯一证据。
                    Assert.ThrowsAny<Exception>(delegate
                    {
                        db.InsertInto<ConstraintScratch>()
                            .Columns(x => new { x.Qty })
                            .Values(new ConstraintScratch { Qty = 0 })
                            .Execute();
                    });

                    Assert.Equal(1L, db.From<ConstraintScratch>().Count());
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 自定义主键名_建表成功且主键真的生效(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    DdlTable table = BuildTable(engine);
                    table.PrimaryKeyName = "PK_SMOKE_CUSTOM";

                    // 这条用例要显式插 Id（才能造主键冲突），而显式插入自增列在 D364 就被
                    //   构建期否决了。所以把 Id 改成普通列 —— 主键名的验证与自增无关。
                    table.Columns[0].IsIdentity = false;

                    // 名字能被数据库接受（长度、引用符、保留字）本身就是一条断言。
                    db.Ddl.CreateTable(table);

                    db.InsertInto<ConstraintScratch>()
                        .Columns(x => new { x.Id, x.Qty })
                        .Values(new ConstraintScratch { Id = 1, Qty = 1 })
                        .Execute();

                    // 主键若没建出来，这条重复插入会成功。
                    Assert.ThrowsAny<Exception>(delegate
                    {
                        db.InsertInto<ConstraintScratch>()
                            .Columns(x => new { x.Id, x.Qty })
                            .Values(new ConstraintScratch { Id = 1, Qty = 2 })
                            .Execute();
                    });
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 自增种子_第一条插入从指定值开始(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    DdlTable table = BuildTable(engine);
                    table.Columns[0].IdentitySeed = 1000;

                    if (engine == DbEngine.Sqlite)
                    {
                        // SQLite 的 AUTOINCREMENT 固定从 1 起，没有种子参数 ⇒ 构建期否决。
                        WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.CreateTable(table); });
                        Assert.Equal("DDL.IDENTITY", ex.Feature);
                        return;
                    }

                    db.Ddl.CreateTable(table);

                    db.InsertInto<ConstraintScratch>()
                        .Columns(x => new { x.Qty })
                        .Values(new ConstraintScratch { Qty = 1 })
                        .Execute();

                    ConstraintScratch stored = db.From<ConstraintScratch>().First();
                    Assert.Equal(1000, stored.Id);
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>
        /// MySQL 的自增步长写不进建表语句 ⇒ 构建期否决（其余四家可带）。
        /// 这条只在 MySQL 上有意义，用方言判定而不是跑五遍同样的断言。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 自增步长_仅MySQL构建期拒绝(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropIfExists(engine, db);
                try
                {
                    DdlTable table = BuildTable(engine);
                    table.Columns[0].IdentitySeed = 10;
                    table.Columns[0].IdentityIncrement = 5;

                    if (engine == DbEngine.MySql || engine == DbEngine.Sqlite)
                    {
                        // MySQL：步长是会话级变量。SQLite：AUTOINCREMENT 固定 +1。
                        WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(
                            delegate { db.Ddl.CreateTable(table); });
                        Assert.Equal("DDL.IDENTITY", ex.Feature);
                        return;
                    }

                    db.Ddl.CreateTable(table);

                    db.InsertInto<ConstraintScratch>()
                        .Columns(x => new { x.Qty })
                        .Values(new ConstraintScratch { Qty = 1 })
                        .Execute();

                    Assert.Equal(10, db.From<ConstraintScratch>().First().Id);
                }
                finally
                {
                    DropIfExists(engine, db);
                }
            }
        }

        /// <summary>CHECK 表达式里的列名引用符按方言给（理由见类注释）。</summary>
        private static string CheckExpr(DbEngine engine)
        {
            // 只有 Oracle 需要显式引号：它的 QuoteIdentifier 保留了小写，未引用的 qty 会被折成大写。
            return engine == DbEngine.Oracle ? "\"qty\" > 0" : "qty > 0";
        }

        private static DdlTable BuildTable(DbEngine engine)
        {
            DdlTable table = new DdlTable();
            table.Name = TableName;
            table.Schema = RealDbTargets.TestSchema;

            DdlColumn id = new DdlColumn();
            id.Name = "id";
            id.ClrType = typeof(int);
            id.IsPrimary = true;
            id.IsIdentity = true;
            id.IsNullable = false;
            table.Columns.Add(id);

            DdlColumn qty = new DdlColumn();
            qty.Name = "qty";
            qty.ClrType = typeof(int);
            qty.IsNullable = false;
            qty.Check = CheckExpr(engine);
            table.Columns.Add(qty);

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
    /// 列约束真库用例的实体映射（与 <c>smoke_constraint</c> 对应）。
    /// <para>
    /// <b>Id 这里刻意不标 <c>IsIdentity</c></b>：实体元数据是<b>插入列清单</b>的判据 ——
    /// 标了自增就不允许显式给 Id，而「自定义主键名」用例必须显式插 Id 才能造出主键冲突。
    /// 表本身的自增与否由 <c>DdlTable</c> 决定，与实体声明无关（读路径也不看这个标记）。
    /// </para>
    /// </summary>
    [Table("smoke_constraint", Schema = RealDbTargets.TestSchema)]
    public class ConstraintScratch
    {
        [Column(Name = "id", IsPrimary = true)]
        public int Id { get; set; }

        [Column(Name = "qty")]
        public int Qty { get; set; }
    }
}
