using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Metadata;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Window
{
    /// <summary>
    /// 窗口函数真库测试的公共脚手架：建 <c>waahdbltest.smoke_win</c>（Oracle / SQLite 折叠成
    /// <c>waahdbltest_smoke_win</c>）、灌固定种子、用完删表。
    /// <para>
    /// <b>种子为什么长这样</b>（三组 9 行）：
    /// <code>
    /// 组 A：10, 20, 20, 30     合计 80，均值 20，最小 10，最大 30，4 行
    /// 组 B： 5,  5,  5, 40     合计 55，均值 13.75，最小 5，最大 40，4 行
    /// 组 C：100                合计 100，均值 100，最小 100，最大 100，1 行
    /// </code>
    /// A 的 <c>20/20</c> 与 B 的 <c>5/5/5</c> 是<b>刻意的并列值</b>：
    /// 没有并列，<c>RANK</c> 与 <c>DENSE_RANK</c> 结果相同、<c>ROWS</c> 与 <c>RANGE</c> 也相同，
    /// 一半的用例会退化成"白测"。
    /// </para>
    /// <para>
    /// 表名带 <c>smoke</c> 前缀是<b>硬要求</b>：库指纹用例靠这个前缀排除瞬态表，
    /// 少一个字母就会让「全量跑」偶发红（真踩过）。
    /// </para>
    /// </summary>
    internal static class WindowScratch
    {
        /// <summary>
        /// xUnit 集合名：<b>共用同一张 <c>smoke_win</c> 的测试类必须进同一个集合</b>，
        /// 否则它们会并行地 <c>DROP/CREATE</c> 同一张表，互相把对方的数据删掉
        /// （实测：全量跑时红 8 条，单跑全绿）。
        /// </summary>
        internal const string CollectionName = "WindowScratch";

        /// <summary>建表 + 灌种子 → 跑用例 → 删表（删表在 finally，用例失败也不留垃圾）。</summary>
        internal static void Run(DbEngine engine, Action<WaahDBLContext> body)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                DropQuietly(engine, db);
                db.Ado.ExecuteSql(CreateDdl(engine));

                db.InsertInto<SmokeWinRow>().Values(Seed()).Execute();

                // 前置确认：种子进对了（后面所有窗口结果都建立在这 9 行上）。
                Assert.Equal(9L, db.From<SmokeWinRow>("w").Count());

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

        /// <summary>三组共 9 行，并列值是刻意的（见类注释）。</summary>
        private static List<SmokeWinRow> Seed()
        {
            return new List<SmokeWinRow>
            {
                new SmokeWinRow { Id = 1, Grp = "A", Amount = 10m },
                new SmokeWinRow { Id = 2, Grp = "A", Amount = 20m },
                new SmokeWinRow { Id = 3, Grp = "A", Amount = 20m },
                new SmokeWinRow { Id = 4, Grp = "A", Amount = 30m },
                new SmokeWinRow { Id = 5, Grp = "B", Amount = 5m },
                new SmokeWinRow { Id = 6, Grp = "B", Amount = 5m },
                new SmokeWinRow { Id = 7, Grp = "B", Amount = 5m },
                new SmokeWinRow { Id = 8, Grp = "B", Amount = 40m },
                new SmokeWinRow { Id = 9, Grp = "C", Amount = 100m }
            };
        }

        private static void DropQuietly(DbEngine engine, WaahDBLContext db)
        {
            try
            {
                db.Ado.ExecuteSql(DropDdl(engine));
            }
            catch
            {
                // 不存在 / 无权限：不影响后续 CREATE 的判定（真建不出来会在下一步报出来）。
            }
        }

        private static string CreateDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "CREATE TABLE [waahdbltest].[smoke_win] ([id] int NOT NULL PRIMARY KEY,"
                        + " [grp] nvarchar(20) NOT NULL, [amount] decimal(18,6) NOT NULL)";

                case DbEngine.MySql:
                    return "CREATE TABLE `waahdbltest`.`smoke_win` (`id` int NOT NULL PRIMARY KEY,"
                        + " `grp` varchar(20) NOT NULL, `amount` decimal(18,6) NOT NULL)";

                case DbEngine.Oracle:
                    return "CREATE TABLE \"waahdbltest_smoke_win\" (\"id\" NUMBER(10) NOT NULL PRIMARY KEY,"
                        + " \"grp\" VARCHAR2(20) NOT NULL, \"amount\" NUMBER(18,6) NOT NULL)";

                case DbEngine.Sqlite:
                    return "CREATE TABLE \"waahdbltest_smoke_win\" (\"id\" INTEGER NOT NULL PRIMARY KEY,"
                        + " \"grp\" TEXT NOT NULL, \"amount\" NUMERIC NOT NULL)";

                default:
                    return "CREATE TABLE \"waahdbltest\".\"smoke_win\" (\"id\" int NOT NULL PRIMARY KEY,"
                        + " \"grp\" varchar(20) NOT NULL, \"amount\" numeric(18,6) NOT NULL)";
            }
        }

        private static string DropDdl(DbEngine engine)
        {
            switch (engine)
            {
                case DbEngine.SqlServer:
                    return "DROP TABLE IF EXISTS [waahdbltest].[smoke_win]";

                case DbEngine.MySql:
                    return "DROP TABLE IF EXISTS `waahdbltest`.`smoke_win`";

                case DbEngine.Oracle:
                    // ORA-00942 = 表不存在；其余错误照抛（不把「没权限」当「不存在」吞掉）。
                    return "BEGIN EXECUTE IMMEDIATE 'DROP TABLE \"waahdbltest_smoke_win\"'; "
                        + "EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;";

                case DbEngine.Sqlite:
                    return "DROP TABLE IF EXISTS \"waahdbltest_smoke_win\"";

                default:
                    return "DROP TABLE IF EXISTS \"waahdbltest\".\"smoke_win\"";
            }
        }
    }
}
