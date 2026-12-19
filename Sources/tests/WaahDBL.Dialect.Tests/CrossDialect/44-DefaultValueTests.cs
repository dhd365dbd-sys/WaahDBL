using System;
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
    /// 「默认值」主题（D141）：<c>UPDATE … SET col = DEFAULT</c> 与 <c>INSERT … 全默认行</c>。
    /// <para>
    /// 这两项的共性：<b>C# 侧没有任何值能表达「交给列的 DEFAULT」</b> —— 传 null / 0 / "" 都是
    /// 「写那个值」，与 DEFAULT 在库里的语义不同（NOT NULL + DEFAULT 7 的列传 null 直接报约束冲突）。
    /// 所以它们必须有真 API，而不是「差个便利方法」。
    /// </para>
    /// <para>
    /// 真库语法事实见 <c>RealDb.Tests/29-GapProbe/01</c> 与 <c>03</c>；本文件只钉<b>渲染产物</b>。
    /// </para>
    /// </summary>
    public class DefaultValueTests
    {
        private static readonly IDialect[] AllDialects = new IDialect[]
        {
            new SqlServerDialect(),
            new MySqlDialect(),
            new PostgreSqlDialect(),
            new OracleDialect(),
            new SqliteDialect()
        };

        private static WaahDBLContext Ctx(IDialect dialect)
        {
            WaahDBLOptions options = new WaahDBLOptions();
            options.Dialect = dialect;
            return new WaahDBLContext(options);
        }

        private static IDialect ByName(string name)
        {
            for (int i = 0; i < AllDialects.Length; i++)
            {
                if (AllDialects[i].Name == name)
                {
                    return AllDialects[i];
                }
            }

            throw new ArgumentException("未知方言：" + name);
        }

        // ═══════════════ ③ UPDATE … SET col = DEFAULT ═══════════════

        [Theory]
        // 四家的产物是同一个关键字，只是标识符引法不同 —— 这正是「一个节点、五种引号」的体现。
        [InlineData("SqlServer", "UPDATE [dbo].[t_order] SET [status] = DEFAULT WHERE [Id] = @p0")]
        [InlineData("PostgreSql", "UPDATE \"dbo\".\"t_order\" SET \"status\" = DEFAULT WHERE \"Id\" = @p0")]
        [InlineData("MySql", "UPDATE `dbo`.`t_order` SET `status` = DEFAULT WHERE `Id` = @p0")]
        [InlineData("Oracle", "UPDATE \"dbo\".\"t_order\" SET \"status\" = DEFAULT WHERE \"Id\" = :p0")]
        public void SetDefault_四方言渲染裸DEFAULT(string dialectName, string expected)
        {
            using (WaahDBLContext db = Ctx(ByName(dialectName)))
            {
                string sql = db.Update<DmlOrderProbe>()
                    .SetDefault(o => o.Status)
                    .Where(o => o.Id == 1)
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>
        /// <b>SQLite 构建期否决</b>：它的 <c>UPDATE</c> 语法里没有 DEFAULT 这个位置
        /// （真库实测 <c>near "DEFAULT": syntax error</c>），且没有等价改写 —— 只能显式写默认值本身。
        /// <para>
        /// 断言「在调用方法的那一刻就抛」而不是渲染期抛：越早报越便宜，且此时还没建任何 SQL。
        /// </para>
        /// </summary>
        [Fact]
        public void SetDefault_SQLite构建期否决并给出路()
        {
            using (WaahDBLContext db = Ctx(new SqliteDialect()))
            {
                WaahDBL.NotSupportedException error = Assert.Throws<WaahDBL.NotSupportedException>(
                    delegate { db.Update<DmlOrderProbe>().SetDefault(o => o.Status); });

                Assert.Equal("SET DEFAULT", error.Feature);
                Assert.Contains("SupportsSetDefault = false", error.Message);
                Assert.Contains("触发器", error.Message);
            }
        }

        /// <summary>
        /// <b>DEFAULT 不是参数</b>：它不产生任何参数，也不占参数预算。
        /// <para>
        /// 这是「为什么不能用一个哨兵值假装 DEFAULT」的直接理由 —— 任何哨兵都会变成 <c>@p0</c>，
        /// 送到库里是「写那个值」。断言参数清单只剩 WHERE 的那一个。
        /// </para>
        /// </summary>
        [Fact]
        public void SetDefault_不产生参数()
        {
            using (WaahDBLContext db = Ctx(new PostgreSqlDialect()))
            {
                RenderedSql rendered = db.Update<DmlOrderProbe>()
                    .SetDefault(o => o.Status)
                    .Where(o => o.Id == 1)
                    .ToRendered();

                Assert.Single(rendered.Parameters);
                Assert.Equal(1, Convert.ToInt32(rendered.Parameters[0].Value));
            }
        }

        /// <summary>
        /// <b>与普通 Set 混用、顺序保持</b>：<c>SET status = @p0, Id = DEFAULT</c> ——
        /// DEFAULT 在赋值列表里就是一个值位，不影响参数编号。
        /// </summary>
        [Fact]
        public void SetDefault_可与普通Set混用且顺序保持()
        {
            using (WaahDBLContext db = Ctx(new PostgreSqlDialect()))
            {
                RenderedSql rendered = db.Update<DmlOrderProbe>()
                    .Set(o => o.Status, "done")
                    .SetDefault(o => o.Id)
                    .Where(o => o.Id == 1)
                    .ToRendered();

                Assert.Equal(
                    "UPDATE \"dbo\".\"t_order\" SET \"status\" = @p0, \"Id\" = DEFAULT WHERE \"Id\" = @p1",
                    rendered.Sql);
                Assert.Equal(2, rendered.Parameters.Count);
            }
        }

        // ═══════════════ ⑤ INSERT … 全默认行 ═══════════════

        [Theory]
        // 省略列形态：三家同形。
        [InlineData("SqlServer", "INSERT INTO [dbo].[t_order] DEFAULT VALUES")]
        [InlineData("PostgreSql", "INSERT INTO \"dbo\".\"t_order\" DEFAULT VALUES")]
        [InlineData("Sqlite", "INSERT INTO \"dbo\".\"t_order\" DEFAULT VALUES")]
        // MySQL 不认 DEFAULT VALUES，空列清单是它的专有写法。
        [InlineData("MySql", "INSERT INTO `dbo`.`t_order` () VALUES ()")]
        // Oracle 两种省略列写法都语法错 ⇒ 构建器补齐列清单，逐列给 DEFAULT。
        [InlineData("Oracle", "INSERT INTO \"dbo\".\"t_order\" (\"Id\", \"status\") VALUES (DEFAULT, DEFAULT)")]
        public void DefaultValues_五方言三种形态(string dialectName, string expected)
        {
            using (WaahDBLContext db = Ctx(ByName(dialectName)))
            {
                RenderedSql rendered = db.InsertInto<DmlOrderProbe>().DefaultValues().ToRendered();

                Assert.Equal(expected, rendered.Sql);
                Assert.Empty(rendered.Parameters);
            }
        }

        /// <summary>
        /// <b>Oracle 形态要跳过自增列</b>：列清单里不该出现由数据库生成的主键。
        /// <para>
        /// 依据：SQL Server 对自增列显式给 DEFAULT 直接报
        /// <c>DEFAULT or NULL are not allowed as explicit identity values</c>（真库实测），
        /// 而本库一贯语义是「自增列由数据库生成、不进列清单」（见 <c>EnsureColumnsResolved</c>）。
        /// Oracle 虽接受 <c>VALUES (DEFAULT)</c> 于自增列，也统一按跳过处理 —— 语义更稳、五家一致。
        /// </para>
        /// </summary>
        [Fact]
        public void DefaultValues_Oracle枚举列时跳过自增列()
        {
            using (WaahDBLContext db = Ctx(new OracleDialect()))
            {
                string sql = db.InsertInto<PpLotDetail>().DefaultValues().ToRendered().Sql;

                Assert.Equal(
                    "INSERT INTO \"dbo\".\"tb_PP_Lotdetail\""
                    + " (\"lot_no\", \"Barcode\", \"Seq\", \"qty\", \"created_at\")"
                    + " VALUES (DEFAULT, DEFAULT, DEFAULT, DEFAULT, DEFAULT)",
                    sql);

                // 自增主键绝不能出现在列清单里（出现即「显式写自增列」）。
                Assert.DoesNotContain("\"Id\"", sql);
            }
        }

        /// <summary>
        /// <b>互斥（两个方向都拦）</b>：<c>DefaultValues</c> 与 <c>Values</c> / <c>Columns</c> 是
        /// 两套互斥意图 —— 任一方先调用，另一方都必须抛，否则渲染器只能「挑一个听」。
        /// </summary>
        [Fact]
        public void DefaultValues_与Values和Columns互斥_两个方向()
        {
            using (WaahDBLContext db = Ctx(new PostgreSqlDialect()))
            {
                // 方向一：先 DefaultValues，后 Values。
                InvalidOperationException after = Assert.Throws<InvalidOperationException>(delegate
                {
                    db.InsertInto<DmlOrderProbe>().DefaultValues().Values(new DmlOrderProbe { Id = 1 });
                });
                Assert.Contains("互斥", after.Message);

                // 方向二：先 Values，后 DefaultValues。
                InvalidOperationException before = Assert.Throws<InvalidOperationException>(delegate
                {
                    db.InsertInto<DmlOrderProbe>()
                        .Values(new DmlOrderProbe[] { new DmlOrderProbe { Id = 1 } })
                        .DefaultValues();
                });
                Assert.Contains("互斥", before.Message);

                // 方向三：先 Columns，后 DefaultValues。
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.InsertInto<DmlOrderProbe>().Columns(o => new { o.Status }).DefaultValues();
                });

                // 重复调用。
                Assert.Throws<InvalidOperationException>(delegate
                {
                    db.InsertInto<DmlOrderProbe>().DefaultValues().DefaultValues();
                });
            }
        }

        /// <summary>
        /// <b>与 OUTPUT / RETURNING 的语序</b>：SS 的 OUTPUT 在 <c>DEFAULT VALUES</c> <b>之前</b>
        /// （真库实测 <c>INSERT INTO t OUTPUT inserted.id DEFAULT VALUES</c> 合法）；
        /// PG / SQLite 的 RETURNING 在<b>之后</b>（与 <c>VALUES … RETURNING …</c> 同语序）。
        /// </summary>
        [Theory]
        [InlineData("SqlServer", "INSERT INTO [dbo].[t_order] OUTPUT inserted.[Id] AS [Id] DEFAULT VALUES")]
        [InlineData("PostgreSql", "INSERT INTO \"dbo\".\"t_order\" DEFAULT VALUES RETURNING \"Id\" AS \"Id\"")]
        [InlineData("Sqlite", "INSERT INTO \"dbo\".\"t_order\" DEFAULT VALUES RETURNING \"Id\" AS \"Id\"")]
        public void DefaultValues_带输出子句时语序正确(string dialectName, string expected)
        {
            using (WaahDBLContext db = Ctx(ByName(dialectName)))
            {
                string sql = db.InsertInto<DmlOrderProbe>()
                    .DefaultValues()
                    .Output(o => new { o.Id })
                    .ToRendered().Sql;

                Assert.Equal(expected, sql);
            }
        }

        /// <summary>
        /// <b>MySQL / Oracle 没有 OUTPUT / RETURNING</b>：能力门禁在 <c>Output(...)</c> 那一刻就否决
        /// （与普通 Insert 同一条守卫，不因为走了 DefaultValues 而绕过）。
        /// </summary>
        [Theory]
        [InlineData("MySql")]
        [InlineData("Oracle")]
        public void DefaultValues_MySQL与Oracle带Output构建期否决(string dialectName)
        {
            using (WaahDBLContext db = Ctx(ByName(dialectName)))
            {
                Assert.Throws<WaahDBL.NotSupportedException>(delegate
                {
                    db.InsertInto<DmlOrderProbe>().DefaultValues().Output(o => new { o.Id });
                });
            }
        }

        /// <summary>
        /// <b>与 bulk 通道互斥</b>：全默认行只有一行，走驱动专有批量灌入没有意义
        /// （且批量通道要求「列清晰 + 有行集」，两者都空）。这里钉住它构建期就抛，
        /// 而不是让用户看到 <c>EnsureHasRows</c> 那种内部报文。
        /// </summary>
        [Fact]
        public void DefaultValues_与bulk通道互斥()
        {
            using (WaahDBLContext db = Ctx(new PostgreSqlDialect()))
            {
                InvalidOperationException error = Assert.Throws<InvalidOperationException>(delegate
                {
                    db.InsertInto<DmlOrderProbe>().DefaultValues().ExecuteBulk(new BulkConfig());
                });

                Assert.Contains("DefaultValues", error.Message);
            }
        }

        // ═══════════════ 能力位 ═══════════════

        /// <summary>
        /// 两条新能力位的逐格断言。<c>SupportsSetDefault</c> 可以走统一的 bool 行断言；
        /// <c>InsertDefaultValuesForm</c> 是枚举，单独断言。
        /// </summary>
        [Fact]
        public void 默认值能力位逐格()
        {
            // 列序：SQL Server ｜ PostgreSQL ｜ MySQL ｜ Oracle ｜ SQLite
            // 列序必须与 AllDialects 一致：SS ｜ MySQL ｜ PG ｜ Oracle ｜ SQLite
            // （不是文档里习惯的 SS｜PG｜MySQL｜Oracle｜SQLite —— 这里以数组实际顺序为准）。
            bool[] setDefault = { true, true, true, true, false };
            InsertDefaultValuesForm[] forms =
            {
                InsertDefaultValuesForm.OmitColumns,      // SQL Server
                InsertDefaultValuesForm.EmptyParens,      // MySQL
                InsertDefaultValuesForm.OmitColumns,      // PostgreSQL
                InsertDefaultValuesForm.EnumerateColumns, // Oracle
                InsertDefaultValuesForm.OmitColumns       // SQLite
            };

            IDialect[] dialects = AllDialects;

            for (int i = 0; i < dialects.Length; i++)
            {
                Assert.True(
                    setDefault[i] == dialects[i].Capabilities.SupportsSetDefault,
                    dialects[i].Name + " 的 SupportsSetDefault 期望 " + setDefault[i]
                    + " 实际 " + dialects[i].Capabilities.SupportsSetDefault);

                Assert.True(
                    forms[i] == dialects[i].Capabilities.InsertDefaultValuesForm,
                    dialects[i].Name + " 的 InsertDefaultValuesForm 期望 " + forms[i]
                    + " 实际 " + dialects[i].Capabilities.InsertDefaultValuesForm);
            }
        }
    }
}
