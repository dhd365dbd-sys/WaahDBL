using System;
using System.Collections.Generic;
using WaahDBL;
using WaahDBL.Dialect;
using WaahDBL.Metadata;
using WaahDBL.Providers.Oracle;
using Xunit;

namespace WaahDBL.Dialect.Tests.TempTable
{
    /// <summary>
    /// <b>Oracle 临时表的索引名必须带本表唯一后缀</b>（M2 / P43）。
    /// <para>
    /// <b>缺陷形态</b>：表名靠 <c>TMP_&lt;逻辑名&gt;_&lt;8位随机&gt;</c> 唯一了，索引名却原样用
    /// <c>.Index("IX_HOT_CODE", …)</c> 里的字面值。而 Oracle 的索引名是 <b>schema 级</b>命名空间 ——
    /// 第二个实例（或第二个会话）建同名索引直接 <c>ORA-00955: 名称已被现有对象使用</c>。
    /// 多实例部署是 MES 的常态，这个坑一上生产就撞。
    /// </para>
    /// <para>
    /// <b>为什么这条能纯单测</b>：唯一性完全体现在 <c>CREATE INDEX</c> 的<b>文本</b>里，
    /// 不需要连库 —— 判据就是「两张不同映射名的临时表，索引名必须不同」。
    /// </para>
    /// </summary>
    public class OracleTempIndexNameTests
    {
        private static IReadOnlyList<ColumnInfo> ColumnsOf<T>()
        {
            return MetadataCache.Get(typeof(T)).Columns;
        }

        [Table("t_idx_probe")]
        public class IndexProbe
        {
            [Column(Name = "sn", IsPrimary = true)]
            public string Sn { get; set; }

            [Column(Name = "code")]
            public string Code { get; set; }
        }

        private static string RenderIndex(OracleDialect dialect, string mappedTable, string indexName)
        {
            return ((ITempTableDialect)dialect).RenderCreateTempIndex(
                mappedTable, null, indexName, ColumnsOf<IndexProbe>());
        }

        [Fact]
        public void 同名索引_不同临时表_渲染出的名字必须不同()
        {
            OracleDialect dialect = new OracleDialect();

            string first = RenderIndex(dialect, "TMP_HOT_AAAA1111", "IX_HOT_CODE");
            string second = RenderIndex(dialect, "TMP_HOT_BBBB2222", "IX_HOT_CODE");

            Assert.NotEqual(first, second);

            // 两个名字都源自用户给的字面名，但各自带上了本表后缀。
            Assert.Contains("IX_HOT_CODE_AAAA1111", first);
            Assert.Contains("IX_HOT_CODE_BBBB2222", second);
        }

        [Fact]
        public void 超长索引名_截前缀保留后缀_且不超过30字节()
        {
            OracleDialect dialect = new OracleDialect();

            string sql = RenderIndex(
                dialect, "TMP_VERY_LONG_LOGICAL_NAME_CCCC3333",
                "IX_A_VERY_LONG_INDEX_NAME_FOR_BARCODE_LOOKUP");

            Assert.Contains("_CCCC3333", sql);

            // 取引号里的名字量长度（Oracle 12.1 及以前的对象名上限是 30 字节）。
            int start = sql.IndexOf('"');
            int end = sql.IndexOf('"', start + 1);
            string name = sql.Substring(start + 1, end - start - 1);

            Assert.True(name.Length <= 30, "索引名超长：实际 " + name.Length + " 字节 —— " + name);
        }
    }
}
