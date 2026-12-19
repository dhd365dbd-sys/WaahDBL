using System;
using System.Collections.Generic;
using Xunit;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// 引擎清单 + 两种「按引擎展开」的 xunit 形态。
    /// <para>
    /// 本工程的测试按 <b>SQL 知识点</b>分文件夹（<c>01-Select/</c>、<c>02-Insert/</c> …），
    /// 引擎不再是目录维度，而是<b>方法参数</b>：同一句 LINQ 用
    /// <c>[RealDbTheory]</c> 在三个引擎上各跑一遍，测试名里带 <c>engine: SqlServer</c>。
    /// </para>
    /// <para>
    /// <b>为什么这样比「每库一个文件」好</b>：三库要跑的是<b>同一个知识点</b>，
    /// 把它写成三份转发，读的人得来回比对才知道「三个文件是不是真的一样」；
    /// 展开成参数之后，一致性是<b>语法层面</b>保证的 —— 数据源只有一处，方法体只有一份。
    /// </para>
    /// </summary>
    public static class RealDbEngines
    {
        /// <summary>五家的固定顺序：报告里总是 SQL Server → MySQL → PostgreSQL → Oracle → SQLite。</summary>
        public static readonly DbEngine[] All = new DbEngine[]
        {
            DbEngine.SqlServer,
            DbEngine.MySql,
            DbEngine.PostgreSql,
            DbEngine.Oracle,
            DbEngine.Sqlite
        };

        /// <summary>
        /// xunit 的 <c>MemberData</c> 源：<b>只展开当前配了连接串的引擎</b>。
        /// <para>
        /// 一条都没配时返回空 —— 但那时 <see cref="RealDbTheoryAttribute"/> 已经在
        /// discovery 期把整组标成 Skip，数据源不会被消费，不会出现「No data found」。
        /// </para>
        /// <para>
        /// 部分配置（只配了一家）时只展开那一家：跑得起来的跑，跑不起来的<b>不出现</b>，
        /// 而不是出现三行然后两行红。
        /// </para>
        /// </summary>
        public static IEnumerable<object[]> Configured()
        {
            for (int i = 0; i < All.Length; i++)
            {
                DbEngine engine = All[i];
                if (RealDbEnvironment.IsConfigured(engine))
                {
                    yield return new object[] { engine };
                }
            }
        }


        /// <summary>该引擎是否可用（连接串已配）。用例内做方言分支时用得上。</summary>
        public static bool IsConfigured(DbEngine engine)
        {
            return RealDbEnvironment.IsConfigured(engine);
        }
    }

    /// <summary>
    /// 跨引擎 Theory：<b>一条用例 × 已配置的引擎数</b>。
    /// <para>
    /// 配 <c>[MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]</c>
    /// 使用。一个引擎都没配时整组 Skip —— 用 Attribute 而不是方法内 <c>return</c>，
    /// 是为了让报告如实显示「跳过」，而不是伪装成「通过」。
    /// </para>
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class RealDbTheoryAttribute : TheoryAttribute
    {
        public RealDbTheoryAttribute()
        {
            if (!RealDbEnvironment.AnyConfigured)
            {
                Skip = "五库连接串都未配置，跳过（真库用例默认不跑；"
                    + "把 WAAHDBL_IT_MSSQL / _MYSQL / _PG / _ORA / _SQLITE 写进仓库根 .realdb.env 后生效）";
            }
        }
    }

    /// <summary>
    /// <b>单引擎</b> Fact：给「只有这一家能做」的方言专属用例用。
    /// <para>
    /// 准入标准很严：只有该引擎能做、别家做不了（<c>OUTPUT</c> / <c>RETURNING</c> /
    /// 构建期否决）。「写法不同但都能跑」不算专属 —— 那些走 <see cref="RealDbTheoryAttribute"/>，
    /// 在方法体里按 <c>engine</c> 分支断言各自的形态。
    /// </para>
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    public sealed class RealDbFactAttribute : FactAttribute
    {
        public RealDbFactAttribute(DbEngine engine)
        {
            if (!RealDbEnvironment.IsConfigured(engine))
            {
                Skip = "未配置 " + RealDbEnvironment.VariableName(engine) + " 连接串，跳过（真库用例默认不跑）";
            }
        }
    }
}
