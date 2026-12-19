using System;
using System.Collections.Generic;
using System.Data;
using System.Threading.Tasks;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Execution;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>原生 SQL 的占位符翻译只翻占位符，不碰字面量</b>（P37）。
    /// <para>
    /// 此前是 <c>sql.Replace("@", ":")</c> —— 连字符串里的 <c>@</c> 一起换：
    /// <c>'user@example.com'</c> 在 Oracle 上变成 <c>'user:example.com'</c>，<b>静默改数据</b>。
    /// </para>
    /// </summary>
    public class NativeSqlPlaceholderTests
    {
        /// <summary>
        /// <b>字符串字面量里的 <c>@</c> 不能被翻译成 <c>:</c></b>：否则
        /// <c>'user@example.com'</c> 在 Oracle 上变成 <c>'user:example.com'</c> —— 静默改数据。
        /// </summary>
        [Fact]
        public void 占位符翻译_不碰字符串字面量()
        {
            string sql = NativeSql.TranslatePlaceholders(
                "SELECT * FROM t WHERE mail = 'user@example.com' AND id = @p0", new ColonPrefixDialect());

            Assert.Equal("SELECT * FROM t WHERE mail = 'user@example.com' AND id = :p0", sql);
        }

        /// <summary>字面量里的双写引号（<c>''</c>）也要正确处理，不能在中间"提前结束"。</summary>
        [Fact]
        public void 占位符翻译_处理双写引号()
        {
            string sql = NativeSql.TranslatePlaceholders(
                "SELECT 'it''s @x' AS a, @p0 FROM t", new ColonPrefixDialect());

            Assert.Equal("SELECT 'it''s @x' AS a, :p0 FROM t", sql);
        }

        /// <summary>引用标识符（<c>"…"</c> / <c>`…`</c>）里的 <c>@</c> 同样不动。</summary>
        [Fact]
        public void 占位符翻译_不碰引用标识符()
        {
            string sql = NativeSql.TranslatePlaceholders(
                "SELECT \"@col\", `@col2` FROM t WHERE id = @p0", new ColonPrefixDialect());

            Assert.Equal("SELECT \"@col\", `@col2` FROM t WHERE id = :p0", sql);
        }

        /// <summary>注释里的 <c>@</c> 不动（行注释与块注释两种）。</summary>
        [Fact]
        public void 占位符翻译_不碰注释()
        {
            string sql = NativeSql.TranslatePlaceholders(
                "SELECT @p0 -- 备注 @x\n/* 块 @y */ FROM t", new ColonPrefixDialect());

            Assert.Equal("SELECT :p0 -- 备注 @x\n/* 块 @y */ FROM t", sql);
        }

        /// <summary><c>@@</c>（SQL Server 全局变量写法）不动，避免改成 <c>::</c>。</summary>
        [Fact]
        public void 占位符翻译_不碰双at()
        {
            string sql = NativeSql.TranslatePlaceholders(
                "SELECT @@ROWCOUNT, @p0", new ColonPrefixDialect());

            Assert.Equal("SELECT @@ROWCOUNT, :p0", sql);
        }

        /// <summary>前缀本来就是 <c>@</c> 的方言：原样返回（零开销快路径）。</summary>
        [Fact]
        public void 占位符翻译_前缀为at时原样返回()
        {
            const string Sql = "SELECT * FROM t WHERE x = @p0 AND y = 'a@b'";

            Assert.Same(Sql, NativeSql.TranslatePlaceholders(Sql, new TestDialect()));
        }
    }
}
