using System;
using System.Collections.Generic;
using System.Globalization;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// <b>验证 PG 的 <c>RETURNING</c> 顺序是否与 <c>VALUES</c> 一致</b>（`ReturnIdentity` 方案 A 的前提）。
    /// <para>
    /// <b>为什么必须先验证这一点</b>：<c>BulkConfig.ReturnIdentity</c> 的「按索引回填」方案
    /// 完全依赖「第 i 个返回的 Id 属于第 i 个输入行」。这个前提在 SQL Server 上是
    /// <b>文档明确不保证</b>的（所以那边要用 <c>row_no</c>），而 PG 的文档<b>没有明写</b>
    /// 顺序保证 —— 它只是二十年来的实现事实。
    /// </para>
    /// <para>
    /// <b>本用例用两件事把它变成可断言的</b>：
    /// </para>
    /// <list type="number">
    /// <item>每行带一个<b>可回溯的业务标记</b>（<c>name = "row-{i}"</c>），
    /// <c>RETURNING</c> 同时返回 <c>id</c> 与 <c>name</c> —— 于是能逐行验证「这行的 Id 是不是这行的」。</item>
    /// <item>数据里故意混入<b>重复值</b>与<b>会被截断精度的值</b>（<c>numeric(18,2)</c> 收 <c>1.23456</c>）——
    /// 证明「顺序」不依赖业务值是否被改写（这正是分组匹配方案的软肋）。</item>
    /// </list>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class PostgreSqlReturningOrderTests
    {
        private const string DdlDrop =
            "DROP TABLE IF EXISTS \"waahdbltest\".\"pg_ret_ord\"";

        private const string DdlCreate =
            "CREATE TABLE \"waahdbltest\".\"pg_ret_ord\" ("
            + "id serial PRIMARY KEY, "
            + "name varchar(50), "
            + "amount numeric(18,2))";

        /// <summary>
        /// <b>1000 行、含重复与精度截断，验证 <c>RETURNING</c> 顺序 == <c>VALUES</c> 顺序</b>。
        /// <para>
        /// 如果这条用例绿，那么「按索引回填Id」在 PG 上是自证的 —— 不需要分组、不需要 <c>row_no</c>。
        /// </para>
        /// </summary>
        [RealDbFact(DbEngine.PostgreSql)]
        public void RETURNING的顺序与VALUES一致()
        {
            const int rowCount = 1000;

            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.PostgreSql))
            {
                db.Ado.ExecuteSql(DdlDrop);
                db.Ado.ExecuteSql(DdlCreate);

                try
                {
                    // 构造 VALUES：name = "row-{i}"（可回溯），amount 前 10 行带精度（会被 numeric(18,2) 截断），
                    // 中段故意制造重复值（name 重复、amount 重复），末段普通。
                    System.Text.StringBuilder values = new System.Text.StringBuilder();

                    for (int i = 0; i < rowCount; i++)
                    {
                        if (i > 0)
                        {
                            values.Append(", ");
                        }

                        string amount;
                        if (i < 10)
                        {
                            // 会被截断：1.23456 → 1.23
                            amount = "1.23456";
                        }
                        else if (i >= 500 && i < 510)
                        {
                            // 重复值：这 10 行除了 name 其他都一样
                            amount = "9.99";
                        }
                        else
                        {
                            amount = "0.00";
                        }

                        values.Append('(')
                            .Append('\'')
                            .Append("row-")
                            .Append(i.ToString(CultureInfo.InvariantCulture))
                            .Append('\'')
                            .Append(", ")
                            .Append(amount)
                            .Append(')');
                    }

                    string sql =
                        "INSERT INTO \"waahdbltest\".\"pg_ret_ord\" (name, amount) VALUES "
                        + values.ToString()
                        + " RETURNING id, name";

                    List<KeyValuePair<long, string>> returned = db.Ado.SqlQuery<KeyValuePair<long, string>>(
                        sql,
                        null,
                        delegate(System.Data.Common.DbDataReader reader)
                        {
                            return new KeyValuePair<long, string>(
                                Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                                Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture));
                        });

                    Assert.Equal(rowCount, returned.Count);

                    // ★ 核心断言：第 i 个返回的行，name 必须是 "row-{i}"。
                    int mismatches = 0;
                    string firstMismatch = null;
                    for (int i = 0; i < returned.Count; i++)
                    {
                        string expected = "row-" + i.ToString(CultureInfo.InvariantCulture);
                        if (!string.Equals(returned[i].Value, expected, StringComparison.Ordinal))
                        {
                            mismatches++;
                            if (firstMismatch == null)
                            {
                                firstMismatch = "第 " + i.ToString(CultureInfo.InvariantCulture)
                                    + " 个返回 [" + returned[i].Value + "] 应为 [" + expected + "]";
                            }
                        }
                    }

                    Assert.True(
                        mismatches == 0,
                        "RETURNING 的顺序与 VALUES 不一致：" + mismatches.ToString(CultureInfo.InvariantCulture)
                        + " 处错位。首个：" + firstMismatch);

                    // 附带断言：Id 严格递增（自增列在同一语句内连续分配）。
                    for (int i = 1; i < returned.Count; i++)
                    {
                        Assert.True(
                            returned[i].Key > returned[i - 1].Key,
                            "Id 未严格递增：位置 " + i.ToString(CultureInfo.InvariantCulture));
                    }
                }
                finally
                {
                    db.Ado.ExecuteSql(DdlDrop);
                }
            }
        }

        /// <summary>
        /// <b>对照：<c>numeric(18,2)</c> 确实截断了精度</b> —— 证明上一条用例的数据里真有"内容变异"，
        /// 而顺序仍然正确（即顺序<b>不依赖值</b>）。
        /// </summary>
        [RealDbFact(DbEngine.PostgreSql)]
        public void 精度截断确实发生_但顺序不受影响()
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(DbEngine.PostgreSql))
            {
                db.Ado.ExecuteSql(DdlDrop);
                db.Ado.ExecuteSql(DdlCreate);

                try
                {
                    db.Ado.ExecuteSql(
                        "INSERT INTO \"waahdbltest\".\"pg_ret_ord\" (name, amount) VALUES "
                        + "('a', 1.23456), ('b', 1.23456)");

                    // 库里已是 1.23（截断），不是 1.23456。
                    object stored = db.Ado.ExecuteScalar(
                        "SELECT DISTINCT amount FROM \"waahdbltest\".\"pg_ret_ord\"");

                    Assert.Equal(1.23m, Convert.ToDecimal(stored, CultureInfo.InvariantCulture));
                }
                finally
                {
                    db.Ado.ExecuteSql(DdlDrop);
                }
            }
        }
    }
}
