using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <c>RenderedSql.ToExecutableSql()</c> —— 把参数占位符内联成值字面量，
    /// 产出一份可直接粘贴到数据库执行的 SQL（调试/验证用）。
    /// <para>
    /// 这是「人肉验证」的辅助出口：<c>Sql</c> 里是 <c>@p0</c> 占位，复制到 SQL 客户端
    /// 跑不起来；<c>ToExecutableSql()</c> 把值内联进去，五库通吃（int 不加引号、字符串
    /// 加引号转义、null → NULL、bool → 1/0）。它不改动 <c>Sql</c>，参数化铁律不受影响。
    /// </para>
    /// </summary>
    public class ExecutableSqlTests
    {
        private static WaahDBLContext CreateContext()
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = new TestDialect();
            return new WaahDBLContext(options);
        }

        [Fact]
        public void 查询链_参数内联为字面量()
        {
            using (WaahDBLContext db = CreateContext())
            {
                RenderedSql rendered = db.From<OrderProbe>()
                    .Where(o => o.Id == 7 && o.Status == "OPEN")
                    .ToRendered();

                string sql = rendered.Sql;
                string exe = rendered.ToExecutableSql();

                // 原 SQL 保持参数化占位，不被改动。
                Assert.Contains("@p0", sql);
                Assert.Contains("@p1", sql);

                // 内联版：占位消失，值落位。
                Assert.DoesNotContain("@p", exe);
                Assert.Contains("= 7", exe);
                Assert.Contains("= 'OPEN'", exe);
            }
        }

        [Fact]
        public void 各类型值_字面量形态正确()
        {
            RenderedSql rendered = new RenderedSql(
                "SELECT * FROM t WHERE a = @p0 AND b = @p1 AND c = @p2 AND d = @p3 AND e = @p4 AND f = @p5 AND g = @p6 AND h = @p7",
                new List<ParameterSpec>
                {
                    new ParameterSpec("@p0", 43659, null, null, null, null),                              // int → 原样
                    new ParameterSpec("@p1", "O'Brien", null, null, null, null),                           // string → 单引号 + '' 转义
                    new ParameterSpec("@p2", true, null, null, null, null),                                // bool → 1/0
                    new ParameterSpec("@p3", null, null, null, null, null),                                // null → NULL
                    new ParameterSpec("@p4", 12.5m, null, null, null, null),                               // decimal → 不变文化
                    new ParameterSpec("@p5", new DateTime(2026, 1, 2, 3, 4, 5), null, null, null, null),   // datetime → 引号
                    new ParameterSpec("@p6", new Guid("00112233-4455-6677-8899-aabbccddeeff"), null, null, null, null), // guid → 引号
                    new ParameterSpec("@p7", (short)1, null, null, null, null),                            // Oracle 归一化后的 short → 原样
                });

            string exe = rendered.ToExecutableSql();

            Assert.Contains("a = 43659", exe);
            Assert.Contains("b = 'O''Brien'", exe);
            Assert.Contains("c = 1", exe);
            Assert.Contains("d = NULL", exe);
            Assert.Contains("e = 12.5", exe);
            Assert.Contains("f = '2026-01-02 03:04:05.000'", exe);
            Assert.Contains("g = '00112233-4455-6677-8899-aabbccddeeff'", exe);
            Assert.Contains("h = 1", exe);
        }

        [Fact]
        public void 参数名按长度降序_不误伤p10()
        {
            // 10 个参数：@p1 若先于 @p10 替换，会把 @p10 的前缀 @p1 替换掉。
            List<ParameterSpec> specs = new List<ParameterSpec>();
            for (int i = 0; i < 10; i++)
            {
                specs.Add(new ParameterSpec("@p" + i, i * 10, null, null, null, null));
            }

            RenderedSql rendered = new RenderedSql(
                "SELECT @p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9",
                specs);

            Assert.Equal(
                "SELECT 0, 10, 20, 30, 40, 50, 60, 70, 80, 90",
                rendered.ToExecutableSql());
        }

        [Fact]
        public void 无参数_原样返回()
        {
            RenderedSql rendered = new RenderedSql("SELECT 1", new List<ParameterSpec>());
            Assert.Equal("SELECT 1", rendered.ToExecutableSql());
        }

        [Fact]
        public void 空字符串参数_输出空字符串字面量()
        {
            RenderedSql rendered = new RenderedSql(
                "SELECT * FROM t WHERE name = @p0",
                new List<ParameterSpec> { new ParameterSpec("@p0", "", null, null, null, null) });

            Assert.Contains("name = ''", rendered.ToExecutableSql());
        }
    }
}
