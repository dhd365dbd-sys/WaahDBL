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
    /// <b>原生 SQL 的实体映射必须与框架其余部分同口径</b>（P37）：
    /// 认 <c>[Column(Name)]</c>、走值转换器。
    /// </summary>
    public class NativeSqlReflectionMappingTests
    {
        [Table("tb_raw_probe", Schema = "dbo")]
        public class RawProbe
        {
            /// <summary>列名与属性名不同：只能靠 [Column(Name)] 对上。</summary>
            [Column(Name = "lot_no", IsPrimary = true)]
            public string LotNo { get; set; }

            /// <summary>带转换器的列（走 ValueConverter）。</summary>
            [Column(Name = "flag_text")]
            [ValueConverter(typeof(BoolToZeroOneStringConverter))]
            public bool Flag { get; set; }
        }

        private static DataTableReader BuildReader()
        {
            DataTable table = new DataTable();
            table.Columns.Add("lot_no", typeof(string));
            table.Columns.Add("flag_text", typeof(string));
            table.Rows.Add("L-1", "1");

            return table.CreateDataReader();
        }

        /// <summary>
        /// <b><c>[Column(Name)]</c> 必须生效</b>：此前只比属性名，于是 <c>lot_no</c> 列对不上
        /// <c>LotNo</c> 属性 —— Strict 模式报"少列"，Partial 模式静默留 default。
        /// </summary>
        [Fact]
        public void 原生映射_认ColumnName()
        {
            using (DataTableReader reader = BuildReader())
            {
                Assert.True(reader.Read());

                RawProbe mapped = NativeSql.MapByReflection<RawProbe>(reader);

                Assert.Equal("L-1", mapped.LotNo);
            }
        }

        /// <summary>
        /// <b>值转换器必须生效</b>：与实体查询同一口径（先按 ProviderType 归一，再 ToModel）。
        /// 此前原生 SQL 直接 <c>CoerceScalar("1", typeof(bool))</c> —— 抛
        /// <c>FormatException</c>，而实体查询那条路却能读出来。
        /// </summary>
        [Fact]
        public void 原生映射_走值转换器()
        {
            using (DataTableReader reader = BuildReader())
            {
                Assert.True(reader.Read());

                RawProbe mapped = NativeSql.MapByReflection<RawProbe>(reader);

                Assert.True(mapped.Flag);
            }
        }
    }
}
