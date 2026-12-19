using System;
using System.Linq;
using System.Reflection;
using WaahDBL.Dialect;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>能力矩阵的可验证性</b>（D246）。
    /// <para>
    /// <b>为什么需要</b>：<c>PROJECT-MEMORY.md</c> 的「现在的事实」写着「57 个公开属性
    /// （55 bool + 2 枚举）」，主计划与账本也反复引用这个数字（D235 就从 52 改到 53）。
    /// 但它是<b>手写数字</b>：加一个能力位时若忘了改文档，读者会拿着一个错的规模去判断改动面。
    /// </para>
    /// <para>
    /// <b>这里锁的不是「53」这个数本身</b>，而是「文档里的数字与代码同源」——
    /// 每次增删能力位都会让这条用例红，从而逼着改文档（或改这里的期望值）。
    /// 与 D245 的字母表护栏同一思路：<b>把口头约定变成可执行断言</b>。
    /// </para>
    /// </summary>
    public class CapabilityMatrixTests
    {
        /// <summary>
        /// 能力位必须是 <b>61 个公开实例属性</b>，其中 <b>59 个 bool + 2 个枚举</b>
        /// （D372 加了「事后增删约束」、D392 加了「INSERT 无键冲突跳过」之后的总数；
        /// 枚举是 RecursionDepthLimitForm / InsertDefaultValuesForm）。
        /// <para>
        /// 两条都要断言：只数总数会漏掉「把一个 bool 换成一个枚举」这种等量替换，
        /// 而那恰好会改变「怎么用这个能力位」的写法。
        /// </para>
        /// </summary>
        [Fact]
        public void 能力位数量_必须与文档一致()
        {
            PropertyInfo[] properties = typeof(DialectCapabilities)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance);

            int total = properties.Length;
            int booleans = properties.Count(delegate(PropertyInfo p) { return p.PropertyType == typeof(bool); });
            int others = total - booleans;

            // P37：+1 项 SumOfIntegralOverflows（SUM(整型列) 返回整型、可能溢出；仅 SQL Server）
            // D364：+3 项 DDL 能力（DdlImplicitCommit / SupportsAlterColumn / SupportsDdlComments）
            // D369：+2 项 DDL 能力（SupportsRename / AltersColumnComment）
            // D372：+1 项 DDL 能力（AltersConstraints：事后能不能增删表级约束；SQLite 为 false）
            // D392：+1 项 DML 能力（SupportsKeylessConflictSkip：INSERT 无键冲突跳过；PG/MySQL/SQLite 为 true）
            //   两项都是 bool，故总数与 bool 数同增，枚举数恒为 2。
            Assert.Equal(61, total);
            Assert.Equal(59, booleans);
            Assert.Equal(2, others);
        }
    }
}
