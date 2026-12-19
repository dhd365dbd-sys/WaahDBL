using System;
using WaahDBL.Metadata;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// 「稳定样本集」实体，映射 <c>waahdbltest.smoke_student</c>。
    /// <para>
    /// <b>为什么单独建一张表，而不是复用 <see cref="Scratch"/></b>：
    /// <list type="bullet">
    /// <item><see cref="Scratch"/> 是 DML 往返用例的专用表，语义是「目标行 / 非目标行」；
    /// 查询用例需要的是「稳定的样本集」，两者混用会让一边清表把另一边的前置数据删掉；</item>
    /// <item>查询用例要的样本列就三样：<c>name</c> 可空、<c>age</c>、<c>score</c>
    /// 这些查询味道很重的列，直接照搬能让「模糊 / 空值 / 聚合」三类例子都有落点。</item>
    /// </list>
    /// </para>
    /// <para>
    /// 表名以 <c>smoke</c> 开头是<b>硬约束</b>：<see cref="RealDbTargets.AssertFingerprint"/> 用
    /// <c>NOT LIKE 'smoke%'</c>（Oracle / SQLite 用 <c>%_smoke_%</c>）把测试自建表排除在
    /// 「71 张业务表」之外，否则并行时会偶发数多一张表。
    /// </para>
    /// </summary>
    [Table("smoke_student", Schema = RealDbTargets.TestSchema)]
    public class Student
    {
        /// <summary>自增主键。每轮 <see cref="RealDbStudentScratch.Recreate"/> 都重建表，id 稳定从 1 起。</summary>
        [Column(Name = "id", IsPrimary = true, IsIdentity = true)]
        public int Id { get; set; }

        /// <summary>可空字符串：同时用来验 <c>IS NULL</c>、<c>&lt;&gt; ''</c> 与 <c>LIKE</c>。</summary>
        [Column(Name = "name")]
        public string Name { get; set; }

        /// <summary>数值列：用来验 <c>&gt;</c> / <c>BETWEEN</c> 这类范围条件。</summary>
        [Column(Name = "age")]
        public int Age { get; set; }

        /// <summary>小数聚合列：<c>MAX</c> / <c>MIN</c> / <c>SUM</c> / <c>AVG</c> 的载体。</summary>
        [Column(Name = "score")]
        public decimal Score { get; set; }

        /// <summary>布尔列：验 <c>DISTINCT</c> 与值位/谓词位的写法差异。</summary>
        [Column(Name = "isactive")]
        public bool IsActive { get; set; }

        /// <summary>时间列：排序与范围查询的样本。</summary>
        [Column(Name = "created")]
        public DateTime Created { get; set; }
    }
}
