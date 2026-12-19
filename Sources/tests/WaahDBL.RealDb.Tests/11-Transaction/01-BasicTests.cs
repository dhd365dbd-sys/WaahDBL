using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Transaction
{
    /// <summary>
    /// <b>事务冒烟测试（V73）</b> —— 在五库真库上验证事务对「所有支持功能」的语义。
    /// <para>
    /// 此前事务只在 SQLite（Integration 层）验证过「能开/能提交/能回滚/能嵌套」，
    /// 五库 RealDb 层对事务<b>零覆盖</b>。本类补齐：Insert / Update / Delete / OUTPUT /
    /// 原生 SQL / 嵌套事务（SAVEPOINT）/ 命名保存点 / 事务内可见性 / 隔离级别。
    /// </para>
    /// <para>
    /// 全部跑在 <see cref="Scratch"/>（<c>waahdbltest.smoke_scratch</c>）这张自建临时表上，
    /// 遵循「EnsureExists + Clear → 执行 → finally Clear」的既有生命周期，绝不碰业务表。
    /// </para>
    /// <para>
    /// ★ 为什么事务冒烟<b>必须真库跑</b>：WaahDBLTransaction 的嵌套事务是「SAVEPOINT 仿真」，
    /// 依赖各驱动的 <c>SAVEPOINT</c> / <c>RELEASE SAVEPOINT</c> 真实语义。假连接不发 SQL，
    /// 单元测试永远无法证明「内层回滚只撤销内层、外层仍可提交」这条核心承诺。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class TransactionTests
    {
        // ─────────────────── ① INSERT 事务提交 / 回滚 ───────────────────

        /// <summary>事务内 Insert 后 Commit：数据真落库、行数正确。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Insert_事务提交_数据落库(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        db.InsertInto<Scratch>()
                            .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                            .Values(new Scratch { Name = "tx-commit", Qty = 12.50m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                            .Execute();

                        tx.Commit();
                    }

                    long count = db.From<Scratch>().Count();
                    Assert.Equal(1, count);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>事务内 Insert 后 Rollback：数据不落库（原子性）。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Insert_事务回滚_数据不落库(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        db.InsertInto<Scratch>()
                            .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                            .Values(new Scratch { Name = "tx-rollback", Qty = 12.50m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                            .Execute();

                        tx.Rollback();
                    }

                    long count = db.From<Scratch>().Count();
                    Assert.Equal(0, count);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// 事务内 Insert 中途失败（违反 NOT NULL 约束）→ 异常传播、事务回滚，
        /// 前若干行也不能落库（要么全插入、要么全不插入）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Insert_事务内失败_整批回滚_无部分数据(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    Assert.ThrowsAny<Exception>(delegate
                    {
                        using (WaahDBLTransaction tx = db.BeginTransaction())
                        {
                            // 先插一行合法的。
                            db.InsertInto<Scratch>()
                                .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                                .Values(new Scratch { Name = "tx-ok", Qty = 1m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                                .Execute();

                            // 再插一行违反 qty NOT NULL：qty 用 SQL NULL 字面量（跨引擎合法），
                            // 其余列参数化 + 引擎适配 flag 类型（规避 PG boolean / Oracle NUMBER(1) 差异）。
                            db.Ado.ExecuteSql(
                                InsertColumnsSql(engine, "NULL"),
                                NativeRowParams(engine, "bad", null));

                            tx.Commit();
                        }
                    });

                    // 关键：第一行合法插入也必须被回滚。
                    long count = db.From<Scratch>().Count();
                    Assert.Equal(0, count);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        // ─────────────────── ② UPDATE 事务回滚 ───────────────────

        /// <summary>事务内 Update 后 Rollback：更新被撤销、原值保留。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Update_事务回滚_原值保留(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    // 基线：插入一行 qty=10。
                    db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "upd", Qty = 10m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                        .Execute();

                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        db.Update<Scratch>()
                            .Set(x => x.Qty, 999m)
                            .Where(x => x.Name == "upd")
                            .Execute();

                        tx.Rollback();
                    }

                    decimal qty = db.From<Scratch>()
                        .Where(x => x.Name == "upd")
                        .Select(x => x.Qty)
                        .First();
                    Assert.Equal(10m, qty);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>事务内 Update 后 Commit：更新生效。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Update_事务提交_更新生效(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "upd-c", Qty = 10m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                        .Execute();

                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        db.Update<Scratch>()
                            .Set(x => x.Qty, 999m)
                            .Where(x => x.Name == "upd-c")
                            .Execute();

                        tx.Commit();
                    }

                    decimal qty = db.From<Scratch>()
                        .Where(x => x.Name == "upd-c")
                        .Select(x => x.Qty)
                        .First();
                    Assert.Equal(999m, qty);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        // ─────────────────── ③ DELETE 事务回滚 ───────────────────

        /// <summary>事务内 Delete 后 Rollback：删除被撤销、行仍存在。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Delete_事务回滚_行仍存在(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "del", Qty = 10m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                        .Execute();

                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        db.Delete<Scratch>()
                            .Where(x => x.Name == "del")
                            .Execute();

                        tx.Rollback();
                    }

                    long count = db.From<Scratch>().Where(x => x.Name == "del").Count();
                    Assert.Equal(1, count);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>事务内 Delete 后 Commit：行真被删除。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Delete_事务提交_行被删除(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "del-c", Qty = 10m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                        .Execute();

                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        db.Delete<Scratch>()
                            .Where(x => x.Name == "del-c")
                            .Execute();

                        tx.Commit();
                    }

                    long count = db.From<Scratch>().Where(x => x.Name == "del-c").Count();
                    Assert.Equal(0, count);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        // ─────────────────── ④ OUTPUT/RETURNING 事务内 ───────────────────

        /// <summary>
        /// 事务内 Insert + OUTPUT/RETURNING：返回标识列，且随事务提交落库。
        /// 仅 SQL Server / PostgreSQL / SQLite（MySQL / Oracle 无 RETURNING 语义）。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Output_事务内返回标识列_提交落库(DbEngine engine)
        {
            if (engine == DbEngine.MySql || engine == DbEngine.Oracle)
            {
                return;   // MySQL / Oracle 无 OUTPUT/RETURNING。
            }

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    int returnedId;
                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        List<int> ids = db.InsertInto<Scratch>()
                            .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                            .Values(new Scratch { Name = "out-tx", Qty = 7.50m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                            .Output<int>(i => i.Id)
                            .ToList();

                        Assert.Single(ids);
                        returnedId = ids[0];

                        tx.Commit();
                    }

                    Assert.True(returnedId > 0);
                    long count = db.From<Scratch>().Where(x => x.Name == "out-tx").Count();
                    Assert.Equal(1, count);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        // ─────────────────── ⑤ 原生 SQL 事务内 ───────────────────

        /// <summary>原生 SQL（ExecuteSql / SqlQuery / SqlScalar）在事务内走同一事务，回滚后不留痕。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 原生SQL_事务内_回滚不留痕(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    string nameCol = ColRef(engine, "name");

                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        // ExecuteSql 写（参数化 + 引擎适配 flag 类型，规避 PG boolean / Oracle NUMBER(1) 差异）。
                        db.Ado.ExecuteSql(InsertColumnsSql(engine, "@q"), NativeRowParams(engine, "native", 1m));

                        // SqlScalar 读（同一事务内能看到未提交数据）。
                        long inTx = db.Ado.SqlScalar<long>(
                            "SELECT COUNT(*) FROM " + RealDbScratch.Rel(engine) + " WHERE " + nameCol + " = 'native'");
                        Assert.Equal(1, inTx);

                        // SqlQuery 读。
                        List<Scratch> rows = db.Ado.SqlQuery<Scratch>(
                            "SELECT * FROM " + RealDbScratch.Rel(engine) + " WHERE " + nameCol + " = 'native'");
                        Assert.Single(rows);

                        tx.Rollback();
                    }

                    long after = db.Ado.SqlScalar<long>(
                        "SELECT COUNT(*) FROM " + RealDbScratch.Rel(engine) + " WHERE " + nameCol + " = 'native'");
                    Assert.Equal(0, after);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>原生 SQL 事务提交后数据落库。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 原生SQL_事务提交_数据落库(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    string nameCol = ColRef(engine, "name");

                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        db.Ado.ExecuteSql(InsertColumnsSql(engine, "@q"), NativeRowParams(engine, "native-c", 1m));

                        tx.Commit();
                    }

                    long after = db.Ado.SqlScalar<long>(
                        "SELECT COUNT(*) FROM " + RealDbScratch.Rel(engine) + " WHERE " + nameCol + " = 'native-c'");
                    Assert.Equal(1, after);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        // ─────────────────── ⑥ 嵌套事务 / SAVEPOINT（核心特性） ───────────────────

        /// <summary>
        /// <b>嵌套事务核心语义</b>：内层回滚只撤销内层（SAVEPOINT），外层仍可提交。
        /// <para>
        /// 这是 WaahDBLTransaction 的核心承诺，此前只在 SQLite 验证过，五库真库零覆盖。
        /// 各驱动对 SAVEPOINT 的支持：SS/PG/MySQL/SQLite/Oracle 均支持（Oracle 用
        /// <c>SAVEPOINT</c> / <c>ROLLBACK TO SAVEPOINT</c> 但无 RELEASE，由框架兼容）。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 嵌套事务_内层回滚_只撤销内层_外层可提交(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    using (WaahDBLTransaction outer = db.BeginTransaction())
                    {
                        db.InsertInto<Scratch>()
                            .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                            .Values(new Scratch { Name = "outer", Qty = 1m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                            .Execute();

                        using (WaahDBLTransaction inner = db.BeginTransaction())
                        {
                            db.InsertInto<Scratch>()
                                .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                                .Values(new Scratch { Name = "inner", Qty = 2m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                                .Execute();

                            inner.Rollback();   // 只回滚到内层保存点
                        }

                        outer.Commit();
                    }

                    Assert.Single(db.From<Scratch>().Where(x => x.Name == "outer").ToList());
                    Assert.Empty(db.From<Scratch>().Where(x => x.Name == "inner").ToList());
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>嵌套事务内层提交</b>：内层 Commit（释放 SAVEPOINT）不终止外层，
        /// 外层仍可继续写并最终提交，两层数据都落库。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 嵌套事务_内层提交_两层数据都落库(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    using (WaahDBLTransaction outer = db.BeginTransaction())
                    {
                        db.InsertInto<Scratch>()
                            .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                            .Values(new Scratch { Name = "outer-c", Qty = 1m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                            .Execute();

                        using (WaahDBLTransaction inner = db.BeginTransaction())
                        {
                            db.InsertInto<Scratch>()
                                .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                                .Values(new Scratch { Name = "inner-c", Qty = 2m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                                .Execute();

                            inner.Commit();
                        }

                        outer.Commit();
                    }

                    Assert.Single(db.From<Scratch>().Where(x => x.Name == "outer-c").ToList());
                    Assert.Single(db.From<Scratch>().Where(x => x.Name == "inner-c").ToList());
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// <b>最外层回滚撤销全部</b>：外层 + 内层所有写入，在最后 Rollback 时一次性全部撤销。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 嵌套事务_最外层回滚_全部撤销(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    using (WaahDBLTransaction outer = db.BeginTransaction())
                    {
                        db.InsertInto<Scratch>()
                            .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                            .Values(new Scratch { Name = "outer-r", Qty = 1m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                            .Execute();

                        using (WaahDBLTransaction inner = db.BeginTransaction())
                        {
                            db.InsertInto<Scratch>()
                                .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                                .Values(new Scratch { Name = "inner-r", Qty = 2m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                                .Execute();

                            inner.Commit();   // 内层释放保存点，但仍在外层事务内
                        }

                        outer.Rollback();    // 最外层回滚 → 两层数据都撤销
                    }

                    Assert.Equal(0, db.From<Scratch>().Count());
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        // ─────────────────── ⑦ 命名保存点 ───────────────────

        /// <summary>命名保存点：SavePoint + RollbackToSavepoint 回滚到指定点，之前的数据保留。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 命名保存点_回滚到指定点_之前数据保留(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        db.InsertInto<Scratch>()
                            .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                            .Values(new Scratch { Name = "sp-before", Qty = 1m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                            .Execute();

                        tx.SavePoint("sp1");

                        db.InsertInto<Scratch>()
                            .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                            .Values(new Scratch { Name = "sp-after", Qty = 2m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                            .Execute();

                        tx.RollbackToSavepoint("sp1");   // 撤销 sp-after，保留 sp-before

                        tx.Commit();
                    }

                    Assert.Single(db.From<Scratch>().Where(x => x.Name == "sp-before").ToList());
                    Assert.Empty(db.From<Scratch>().Where(x => x.Name == "sp-after").ToList());
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        // ─────────────────── ⑧ 事务内可见性 ───────────────────

        /// <summary>事务内（同一连接）能读到本事务未提交的写入。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 事务内可见性_同一连接读到未提交数据(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        db.InsertInto<Scratch>()
                            .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                            .Values(new Scratch { Name = "vis", Qty = 5m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                            .Execute();

                        // 未提交，但同一连接应能读到。
                        long inTx = db.From<Scratch>().Where(x => x.Name == "vis").Count();
                        Assert.Equal(1, inTx);

                        tx.Rollback();
                    }
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        // ─────────────────── ⑨ 隔离级别 ───────────────────

        /// <summary>默认隔离级别：能开、能提交、能回滚，不抛。</summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 隔离级别_默认_能开能提交(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        db.InsertInto<Scratch>()
                            .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                            .Values(new Scratch { Name = "iso-default", Qty = 1m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                            .Execute();

                        tx.Commit();
                    }

                    Assert.Single(db.From<Scratch>().Where(x => x.Name == "iso-default").ToList());
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// 显式隔离级别（Serializable）：SQLite 驱动唯一确定接受的级别，真库上能开能提交。
        /// 其余引擎的隔离级别支持面由驱动决定，此处只钉 SQLite（确定性最高）。
        /// </summary>
        [RealDbFact(DbEngine.Sqlite)]
        public void 隔离级别_Serializable_SQLite能开能提交()
        {
            DbEngine engine = DbEngine.Sqlite;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    using (WaahDBLTransaction tx = db.BeginTransaction(IsolationLevel.Serializable))
                    {
                        db.InsertInto<Scratch>()
                            .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                            .Values(new Scratch { Name = "iso-ser", Qty = 1m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                            .Execute();

                        tx.Commit();
                    }

                    Assert.Single(db.From<Scratch>().Where(x => x.Name == "iso-ser").ToList());
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        // ─────────────────── ⑩ Dispose 兜底回滚 ───────────────────

        /// <summary>
        /// 事务句柄 Dispose（未显式 Commit/Rollback）时自动回滚本层，数据不落库。
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void Dispose兜底_未提交自动回滚(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);
                try
                {
                    using (WaahDBLTransaction tx = db.BeginTransaction())
                    {
                        db.InsertInto<Scratch>()
                            .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                            .Values(new Scratch { Name = "dispose", Qty = 1m, Flag = true, Created = new DateTime(2026, 1, 2, 3, 4, 5) })
                            .Execute();

                        // 不 Commit、不 Rollback，直接走 using 的 Dispose → 回滚本层。
                    }

                    long count = db.From<Scratch>().Where(x => x.Name == "dispose").Count();
                    Assert.Equal(0, count);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        // ─────────────────── 基建（引擎适配的列名/INSERT 拼装） ───────────────────

        /// <summary>
        /// 按引擎引用列名。Oracle/SQLite 的 scratch 列是「小写带引号」建出来的，
        /// 裸写标识符会被转大写（Oracle）或失配，故统一走 <see cref="RealDbTargets.Quote"/>。
        /// </summary>
        private static string ColRef(DbEngine engine, string column)
        {
            return RealDbTargets.Quote(engine, column);
        }

        /// <summary>
        /// 拼一条「INSERT INTO &lt;scratch&gt; (&lt;引用的列清单&gt;) VALUES (@n, &lt;qty&gt;, @f, @c)」。
        /// <para>
        /// 列名按引擎适配引用（规避 Oracle/SQLite 标识符大小写失配）；name/flag/created 用参数占位符。
        /// qty 列由调用方给：<c>"@q"</c>（参数化，正常插入）或 <c>"NULL"</c>（SQL NULL 字面量，触发 NOT NULL 违反）。
        /// </para>
        /// </summary>
        private static string InsertColumnsSql(DbEngine engine, string qtyValue)
        {
            return "INSERT INTO " + RealDbScratch.Rel(engine)
                + " (" + ColRef(engine, "name") + ", " + ColRef(engine, "qty") + ", "
                + ColRef(engine, "flag") + ", " + ColRef(engine, "created") + ")"
                + " VALUES (@n, " + qtyValue + ", @f, @c)";
        }

        /// <summary>
        /// 构造原生 INSERT 的参数字典，<b>flag 类型按引擎适配</b>：
        /// PostgreSQL 的 flag 是 <c>boolean</c>（传 C# bool），Oracle 的 flag 是 <c>NUMBER(1)</c>（传 int 1），
        /// 其余（SS bit / MySQL tinyint / SQLite integer）int 1 均可。created 传 DateTime，由驱动转库类型。
        /// </summary>
        private static Dictionary<string, object> NativeRowParams(DbEngine engine, string name, decimal? qty)
        {
            Dictionary<string, object> ps = new Dictionary<string, object>();
            ps["n"] = name;
            if (qty.HasValue)
            {
                ps["q"] = qty.Value;
            }

            // flag：PG boolean，其余用 int 1（Oracle NUMBER(1) / SS bit / MySQL tinyint / SQLite integer）。
            ps["f"] = engine == DbEngine.PostgreSql ? (object)true : (object)1;

            ps["c"] = new DateTime(2026, 1, 2, 3, 4, 5);
            return ps;
        }
    }
}
