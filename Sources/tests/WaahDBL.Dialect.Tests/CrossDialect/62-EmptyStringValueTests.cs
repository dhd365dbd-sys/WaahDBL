using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Providers.MySql;
using WaahDBL.Providers.Oracle;
using WaahDBL.Providers.PostgreSql;
using WaahDBL.Providers.SqlServer;
using WaahDBL.Providers.Sqlite;
using Xunit;

namespace WaahDBL.Dialect.Tests.CrossDialect
{
    /// <summary>
    /// 空字符串<b>值位</b>门禁（D202）：Oracle 把 <c>''</c> 当 NULL，值位空串会静默变 NULL。
    /// <para>
    /// 与 D186（<b>比较</b>位置）分工：那条管 <c>x.S == ""</c> 恒不匹配，
    /// 这条管「<c>""</c> 被当作一个值发出去」—— 投影、函数实参、<c>CASE</c> 分支、<c>VALUES</c> 值行。
    /// 真库实测（Oracle）：<c>SELECT ''</c> → NULL、<c>COALESCE(x,'')</c> 兜底失效、
    /// <c>LENGTH('')</c> → NULL、<c>CASE THEN ''</c> → NULL。
    /// </para>
    /// <para>
    /// <b>同样重要的一半是「不许拦过头」</b>：<c>x.S + ""</c> / <c>Concat(x.S, "")</c>
    /// 在 Oracle 上等价于 <c>x.S</c>（<c>||</c> 把 NULL 当空串），
    /// <c>Replace(s, "-", "")</c> 的删除语义也一致 —— 这两类必须放行，否则是在制造 bug。
    /// </para>
    /// </summary>
    public class EmptyStringValueTests
    {
        private static IDialect CreateDialect(string dialectName)
        {
            switch (dialectName)
            {
                case "SqlServer": return new SqlServerDialect();
                case "PostgreSql": return new PostgreSqlDialect();
                case "MySql": return new MySqlDialect();
                case "Oracle": return new OracleDialect();
                case "Sqlite": return new SqliteDialect();
                default: throw new ArgumentException("未知方言：" + dialectName, "dialectName");
            }
        }

        private static WaahDBLContext Ctx(string dialectName)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = CreateDialect(dialectName);
            return new WaahDBLContext(options);
        }

        // ───────────────────── 该拦的：Oracle 上空串成 NULL ─────────────────────

        [Fact]
        public void Oracle_投影常量空串_构建期否决()
        {
            using (WaahDBLContext db = Ctx("Oracle"))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<PpLotDetail>().Select(x => new { V = "" }).ToRendered();
                });

                Assert.Contains("空字符串", ex.Message);
                Assert.Contains("NULL", ex.Message);
                Assert.Contains("拼接", ex.Message);   // 报文要点明「拼接不受影响」，否则用户会以为全禁
            }
        }

        [Fact]
        public void Oracle_Coalesce兜底空串_构建期否决()
        {
            using (WaahDBLContext db = Ctx("Oracle"))
            {
                WaahDBL.NotSupportedException ex = Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<PpLotDetail>()
                        .Select(x => new { V = Sql.Func.Coalesce(x.LotNo, "") })
                        .ToRendered();
                });

                Assert.Contains("COALESCE", ex.Message);
            }
        }

        [Fact]
        public void Oracle_Length空串_构建期否决()
        {
            using (WaahDBLContext db = Ctx("Oracle"))
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<PpLotDetail>().Select(x => new { V = Sql.Func.Length("") }).ToRendered();
                });
            }
        }

        [Fact]
        public void Oracle_Case分支空串_构建期否决()
        {
            using (WaahDBLContext db = Ctx("Oracle"))
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<PpLotDetail>()
                        .Select(x => new { V = Sql.CaseWhen(x.Qty > 0m, "").Else("x").End() })
                        .ToRendered();
                });
            }
        }

        [Fact]
        public void Oracle_闭包变量空串_同样否决()
        {
            string empty = "";

            using (WaahDBLContext db = Ctx("Oracle"))
            {
                // 闭包变量走 VisitMember 的求值分支，不是字面量 —— 口径必须一致。
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<PpLotDetail>().Select(x => new { V = empty }).ToRendered();
                });
            }
        }

        [Fact]
        public void Oracle_ValuesRaw写空串_构建期否决()
        {
            using (WaahDBLContext db = Ctx("Oracle"))
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<PpLotDetail>()
                        .ValuesRaw(() => new { LotNo = "", Barcode = "B" })
                        .ToRendered();
                });
            }
        }

        // ───────────────── 不该拦的：空串在这些位置等价于原意 ─────────────────

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void 字符串拼接的空串_五方言都放行(string dialectName)
        {
            using (WaahDBLContext db = Ctx(dialectName))
            {
                // x.Name + "" 在 Oracle 上是 `"name" || NULL` = "name"（|| 把 NULL 当空串）。
                db.From<PpLotDetail>().Select(x => new { V = x.LotNo + "" }).ToRendered();
            }
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void Concat的空串_五方言都放行(string dialectName)
        {
            using (WaahDBLContext db = Ctx(dialectName))
            {
                db.From<PpLotDetail>().Select(x => new { V = Sql.Func.Concat(x.LotNo, "") }).ToRendered();
            }
        }

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        [InlineData("Sqlite")]
        public void Replace的第三个实参空串_五方言都放行(string dialectName)
        {
            using (WaahDBLContext db = Ctx(dialectName))
            {
                // Oracle 的 REPLACE(s, from, NULL) 语义正是「删除 from」，与其余四家一致。
                db.From<PpLotDetail>()
                    .Where(x => Sql.Func.Replace(x.LotNo, "-", "") == "abc")
                    .ToRendered();
            }
        }

        [Fact]
        public void Oracle_Replace的第二个实参空串_仍然否决()
        {
            using (WaahDBLContext db = Ctx("Oracle"))
            {
                // 只放行「删除语义」的第三个实参；from 为空串在 Oracle 上恒等于原串。
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.From<PpLotDetail>()
                        .Where(x => Sql.Func.Replace(x.LotNo, "", "x") == "abc")
                        .ToRendered();
                });
            }
        }

        // ───────────── 非 Oracle：能力位为 true，空串是正常值，不能误伤 ─────────────

        [Theory]
        [InlineData("SqlServer")]
        [InlineData("PostgreSql")]
        [InlineData("MySql")]
        [InlineData("Sqlite")]
        public void 其余四家_投影常量空串_正常参数化(string dialectName)
        {
            using (WaahDBLContext db = Ctx(dialectName))
            {
                RenderedSql rendered = db.From<PpLotDetail>().Select(x => new { V = "" }).ToRendered();

                Assert.Single(rendered.Parameters);
                Assert.Equal("", rendered.Parameters[0].Value);
            }
        }
    }
}
