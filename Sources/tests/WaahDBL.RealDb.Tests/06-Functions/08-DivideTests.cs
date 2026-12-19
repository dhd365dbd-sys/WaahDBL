using System;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// 除零（A9 / O4，D203）五引擎实跑。
    /// <para>
    /// 真库取证确认五家分裂：SQL Server / PostgreSQL / Oracle 抛异常，
    /// <b>MySQL / SQLite 返回 NULL</b>。所以「整数除法截断」与「除零」这两件事
    /// 都不能只靠金样——必须在每个引擎上真跑一遍，看它到底给的是 NULL、异常还是错值。
    /// </para>
    /// <para>
    /// 三条契约：① <c>SafeDivide</c> 除零得 NULL（不是异常、不是 0）；
    /// ② 非零除法的商正确（含 decimal 与 int/int 两种）；③ 带兜底时除零取 fallback。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class DivideTests
    {
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void SafeDivide_除零得NULL_非零得商(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "div", Qty = 10m, Flag = true, Created = new DateTime(2026, 1, 1) })
                        .Execute();

                    // ① 除零 → NULL。这是五家唯一统一的形态（裸 `/` 在三家会抛异常）。
                    decimal? byZero = db.From<Scratch>()
                        .Select(x => new { V = Sql.Func.SafeDivide(x.Qty, 0m) })
                        .First().V;

                    Assert.Null(byZero);

                    // ② 非零除法：decimal 精确除。
                    decimal? normal = db.From<Scratch>()
                        .Select(x => new { V = Sql.Func.SafeDivide(x.Qty, 4m) })
                        .First().V;

                    Assert.Equal(2.5m, normal);

                    // ③ 带兜底：除零取 fallback，非零仍是商。
                    decimal fallbackOnZero = db.From<Scratch>()
                        .Select(x => new { V = Sql.Func.SafeDivide(x.Qty, 0m, -1m) })
                        .First().V;

                    Assert.Equal(-1m, fallbackOnZero);

                    decimal fallbackOnNormal = db.From<Scratch>()
                        .Select(x => new { V = Sql.Func.SafeDivide(x.Qty, 4m, -1m) })
                        .First().V;

                    Assert.Equal(2.5m, fallbackOnNormal);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// int 通道的除零：<c>SafeDivide(int, int)</c> 同样返回 NULL（不是异常）。
        /// <para>
        /// 整数「向零截断」的语义由 D186 的真库用例覆盖
        /// （<c>47-IntegerSemantics/01-IntegerSemanticsResultTests</c> 与
        /// <c>63-SafeDivideTests.SafeDivide_整数整除仍按D186截断</c> 的 TRUNC/TRUNCATE 金样）；
        /// 这里只补「int 类型下除零也是 NULL」——<c>Id</c> 是表上唯一的真 int 列。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void SafeDivide_整数通道除零得NULL(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "intdiv", Qty = 7m, Flag = true, Created = new DateTime(2026, 1, 1) })
                        .Execute();

                    int? zero = db.From<Scratch>()
                        .Select(x => new { V = Sql.Func.SafeDivide(x.Id, 0) })
                        .First().V;

                    Assert.Null(zero);

                    // 非零：Id 是自增，取出来再断言「商 = id / 2 的整数部分」。
                    int id = db.From<Scratch>().Where(x => x.Name == "intdiv").Select(x => x.Id).Single();

                    int? normal = db.From<Scratch>()
                        .Where(x => x.Name == "intdiv")
                        .Select(x => new { V = Sql.Func.SafeDivide(x.Id, 2) })
                        .First().V;

                    Assert.Equal(id / 2, normal);
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }

        /// <summary>
        /// 裸 `/ 0` 的原始行为（钉住「为什么需要 SafeDivide」）：
        /// SQL Server / PostgreSQL / Oracle 抛，MySQL / SQLite 返回 NULL。
        /// <para>
        /// 这条<b>故意不统一</b>——它记录的是数据库事实，用来防止以后有人
        /// 误以为「加个守卫就能让五家一致」。真正的统一形态是 <c>SafeDivide</c>。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.Oracle)]
        public void Oracle_裸除法除零_仍抛异常()
        {
            DbEngine engine = DbEngine.Oracle;

            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbScratch.EnsureExists(engine, db);
                RealDbScratch.Clear(engine, db);

                try
                {
                    // 存一个 0：除数必须<b>来自列</b>，因为「常量 0 除数」已被构建期否决（D203）。
                    db.InsertInto<Scratch>()
                        .Columns(x => new { x.Name, x.Qty, x.Flag, x.Created })
                        .Values(new Scratch { Name = "raw", Qty = 0m, Flag = true, Created = new DateTime(2026, 1, 1) })
                        .Execute();

                    // decimal? 也接不住 —— 异常发生在引擎里，不是 NULL 映射问题。
                    Assert.ThrowsAny<Exception>(delegate
                    {
                        db.From<Scratch>()
                            .Select(x => new { V = (decimal?)(x.Qty / x.Qty) })
                            .First();
                    });
                }
                finally
                {
                    RealDbScratch.Clear(engine, db);
                }
            }
        }
    }
}
