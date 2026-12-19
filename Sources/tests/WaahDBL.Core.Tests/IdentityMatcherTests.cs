using System;
using System.Collections.Generic;
using System.Reflection;
using WaahDBL;
using WaahDBL.Execution;
using WaahDBL.Metadata;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>批量插入 Id 回填：按位置</b>（<see cref="IdentityMatcher"/>）。
    /// <para>
    /// ★ <b>为什么不测「业务列分组」</b>：那种方案在库端改写列值时会静默错配
    /// （两行的 <c>decimal</c> 截断成同一个值 → 被当成同一组 → Id 互换）。
    /// 本类只信位置，所以用例只钉「位置」这一件事 —— 以及 SQL Server 的 <c>row_no</c> 排序。
    /// </para>
    /// </summary>
    public class IdentityMatcherTests
    {
        public class Probe
        {
            public int Id { get; set; }

            public string Name { get; set; }

            public decimal Amount { get; set; }
        }

        private static ColumnInfo IdentityColumn()
        {
            PropertyInfo property = typeof(Probe).GetProperty("Id");
            return ColumnInfo.ForProjection(property);
        }

        /// <summary>
        /// <b>按位置回填</b>：<c>ids[i]</c> 写入第 i 个实体，<b>不看任何业务值</b>。
        /// </summary>
        [Fact]
        public void 按位置回填_不看业务值()
        {
            List<object> entities = new List<object>
            {
                new Probe { Name = "n1", Amount = 1.5m },
                new Probe { Name = "n2", Amount = 2.5m },
                new Probe { Name = "n3", Amount = 3.5m },
            };

            IdentityMatcher.ApplyByIndex(
                entities,
                IdentityColumn(),
                new List<long> { 101, 102, 103 });

            Assert.Equal(101, ((Probe)entities[0]).Id);
            Assert.Equal(102, ((Probe)entities[1]).Id);
            Assert.Equal(103, ((Probe)entities[2]).Id);
        }

        /// <summary>
        /// <b>业务值相同也不影响位置回填</b> —— 两行数据一样时，各自拿自己位置的 Id。
        /// <para>（分组方案在这里会把它们当成一组、Id 可能互换；位置方案不会。）</para>
        /// </summary>
        [Fact]
        public void 业务值相同_各拿各的位置()
        {
            List<object> entities = new List<object>
            {
                new Probe { Name = "dup", Amount = 9m },
                new Probe { Name = "dup", Amount = 9m },
            };

            IdentityMatcher.ApplyByIndex(
                entities,
                IdentityColumn(),
                new List<long> { 201, 202 });

            Assert.Equal(201, ((Probe)entities[0]).Id);
            Assert.Equal(202, ((Probe)entities[1]).Id);
        }

        /// <summary><b>数量不一致 ⇒ 抛</b>（不猜）。</summary>
        [Fact]
        public void 数量不一致_抛()
        {
            List<object> entities = new List<object>
            {
                new Probe { Name = "a" },
                new Probe { Name = "b" },
            };

            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                delegate
                {
                    IdentityMatcher.ApplyByIndex(entities, IdentityColumn(), new List<long> { 1 });
                });

            Assert.Contains("不一致", ex.Message);
        }

        /// <summary>
        /// <b>SQL Server：<c>row_no</c> 乱序也能正确回填</b>。
        /// <para>
        /// 模拟 <c>OUTPUT</c> 顺序被打乱：返回 [(id=77, row_no=2), (id=55, row_no=0), (id=66, row_no=1)]。
        /// 回填后必须是 <c>entities[0]=55 / [1]=66 / [2]=77</c>。
        /// </para>
        /// </summary>
        [Fact]
        public void 按row_no回填_乱序也正确()
        {
            List<object> entities = new List<object>
            {
                new Probe { Name = "a" },
                new Probe { Name = "b" },
                new Probe { Name = "c" },
            };

            IdentityMatcher.ApplyByRowIndex(
                entities,
                IdentityColumn(),
                new List<long> { 77, 55, 66 },
                new List<int> { 2, 0, 1 });

            Assert.Equal(55, ((Probe)entities[0]).Id);
            Assert.Equal(66, ((Probe)entities[1]).Id);
            Assert.Equal(77, ((Probe)entities[2]).Id);
        }

        /// <summary><b>SQL Server：<c>row_no</c> 重复 ⇒ 抛</b>（<c>OUTPUT</c> 返回了重复行）。</summary>
        [Fact]
        public void 按row_no回填_重复索引抛()
        {
            List<object> entities = new List<object>
            {
                new Probe { Name = "a" },
                new Probe { Name = "b" },
            };

            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                delegate
                {
                    IdentityMatcher.ApplyByRowIndex(
                        entities,
                        IdentityColumn(),
                        new List<long> { 1, 2, 3 },
                        new List<int> { 0, 0, 1 });
                });

            Assert.Contains("两次", ex.Message);
        }

        /// <summary><b>SQL Server：某行没返回 ⇒ 抛</b>（不能少配一行还当成功）。</summary>
        [Fact]
        public void 按row_no回填_缺行抛()
        {
            List<object> entities = new List<object>
            {
                new Probe { Name = "a" },
                new Probe { Name = "b" },
            };

            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
                delegate
                {
                    IdentityMatcher.ApplyByRowIndex(
                        entities,
                        IdentityColumn(),
                        new List<long> { 1 },
                        new List<int> { 0 });
                });

            Assert.Contains("没有出现", ex.Message);
        }
    }
}
