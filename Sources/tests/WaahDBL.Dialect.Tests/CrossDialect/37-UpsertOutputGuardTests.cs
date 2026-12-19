using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// <b>UPSERT OUTPUT 的构建期守卫</b>（D261 / D263）。
    /// <para>
    /// 这些守卫的价值不在于「拦住了」，而在于<b>拦住的方式</b>：每一条都对应一种
    /// 「不拦就会静默出错」的组合 —— 结果被丢弃、行数对不上、或者干脆少了一半数据。
    /// </para>
    /// </summary>
    public class UpsertOutputGuardTests
    {
        private static WaahDBLContext Create(IDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            return new WaahDBLContext(options);
        }

        private static List<UpsertProbe> Rows(int count)
        {
            List<UpsertProbe> rows = new List<UpsertProbe>(count);
            for (int i = 0; i < count; i++)
            {
                rows.Add(new UpsertProbe { LotNo = "LOT-OUT-" + i, Seq = i, Qty = 1m, Remark = "r" });
            }

            return rows;
        }

        /// <summary><b>MySQL / Oracle 没有回读语法的方言，构建期就否决。</b></summary>
        [Fact]
        public void 不支持的方言_构建期否决()
        {
            foreach (IDialect dialect in new IDialect[] { new MySqlDialect(), new OracleDialect() })
            {
                using (WaahDBLContext db = Create(dialect))
                {
                    Assert.ThrowsAny<Exception>(delegate
                    {
                        db.Upsert<UpsertProbe>()
                            .Values(Rows(1))
                            .On(x => new { x.LotNo, x.Seq })
                            .Output(x => new { x.LotNo });
                    });
                }
            }
        }

        /// <summary>
        /// <b><c>Output</c> 之后不许再调 <c>Execute</c> / <c>ExecuteAsync</c> / <c>ToRendered</c>。</b>
        /// <para>
        /// 它们走 <c>ExecuteNonQuery</c>，<b>不读结果集</b> —— 用户以为两者能叠加，
        /// 实际是「行被静默丢弃」（或 SQL Server 上执行报错）。
        /// </para>
        /// </summary>
        [Fact]
        public void Output之后调Execute或ToRendered_抛()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                UpsertBuilder<UpsertProbe> builder = db.Upsert<UpsertProbe>()
                    .Values(Rows(1))
                    .On(x => new { x.LotNo, x.Seq });

                builder.Output(x => new { x.LotNo });

                Assert.Throws<InvalidOperationException>(delegate { builder.Execute(); });
                Assert.Throws<InvalidOperationException>(delegate { builder.ToRendered(); });
            }
        }

        /// <summary>
        /// <b>行数超过单条语句容量时否决。</b>
        /// <para>
        /// OUTPUT 要求「一条语句」，而分块会把一批拆成多条 —— 每条只回读自己那几十行，
        /// 调用方拿到的是一堆互不相干的片段。这里直接否决（与 Insert 同规），
        /// 而不是静默忽略 BatchSize。
        /// </para>
        /// </summary>
        [Fact]
        public void 行数超单条容量_否决()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                Assert.ThrowsAny<Exception>(delegate
                {
                    db.Upsert<UpsertProbe>()
                        .Values(Rows(2000))
                        .On(x => new { x.LotNo, x.Seq })
                        .Output(x => new { x.LotNo });
                });
            }
        }

        /// <summary><b><c>UseTempDB</c> 与 Output 互斥</b>（临时表是四步，OUTPUT 只能挂一条）。</summary>
        [Fact]
        public void UseTempDB与Output互斥()
        {
            using (WaahDBLContext db = Create(new PostgreSqlDialect()))
            {
                Assert.ThrowsAny<Exception>(delegate
                {
                    db.Upsert<UpsertProbe>()
                        .Values(Rows(2))
                        .On(x => new { x.LotNo, x.Seq })
                        .Config(c => c.UseTempDB = true)
                        .Output(x => new { x.LotNo });
                });
            }
        }

        /// <summary>
        /// <b>PG / SQLite 上不能用 <c>deleted</c>（旧值）投影</b>（D265）。
        /// <para>
        /// 它们的 <c>RETURNING</c> 只有「写入后的行」，而且渲染器会<b>忽略伪表名</b> ——
        /// <c>Output((i, d) =&gt; new { Old = d.Qty, New = i.Qty })</c> 会被渲成
        /// <c>RETURNING "qty" AS "Old", "qty" AS "New"</c>：两列都是新值，<b>Old 静默等于 New</b>。
        /// </para>
        /// </summary>
        [Fact]
        public void PG与SQLite_旧值投影_构建期否决()
        {
            foreach (IDialect dialect in new IDialect[] { new PostgreSqlDialect(), new SqliteDialect() })
            {
                using (WaahDBLContext db = Create(dialect))
                {
                    NotSupportedException error = Assert.Throws<NotSupportedException>(delegate
                    {
                        db.Upsert<UpsertProbe>()
                            .Values(Rows(1))
                            .On(x => new { x.LotNo, x.Seq })
                            .Output((inserted, deleted) => new { New = inserted.Qty, Old = deleted.Qty });
                    });

                    Assert.Contains("旧值", error.Message);
                }
            }
        }

        /// <summary><b><c>From(查询)</c> 与 Output 互斥</b>（投影与目标列的对应要到渲染期才定）。</summary>
        [Fact]
        public void From与Output互斥()
        {
            using (WaahDBLContext db = Create(new SqliteDialect()))
            {
                IProjection<UpsertProbe> source = db.From<UpsertProbe>()
                    .Select(x => new UpsertProbe { LotNo = x.LotNo, Seq = x.Seq, Qty = x.Qty, Remark = x.Remark });

                Assert.ThrowsAny<Exception>(delegate
                {
                    db.Upsert<UpsertProbe>()
                        .From(source)
                        .On(x => new { x.LotNo, x.Seq })
                        .Output(x => new { x.LotNo });
                });
            }
        }
    }
}
