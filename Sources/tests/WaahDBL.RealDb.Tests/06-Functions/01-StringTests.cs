using System;
using System.Collections.Generic;
using System.Linq;
using WaahDBL;
using WaahDBL.RealDb.Tests.Infrastructure;
using Xunit;

namespace WaahDBL.RealDb.Tests.Functions
{
    /// <summary>
    /// <b>§9.3 字符串函数</b> —— 出现在 <c>WHERE</c> 里的函数族。
    /// <para>
    /// 函数不改变语句结构，但决定「谓词里能写什么」。跨库差异最大的三处是
    /// <b>大小写</b>（<c>UPPER</c> 三家都有）、<b>长度</b>（<c>LENGTH</c> vs <c>LEN</c>；
    /// <c>LEN</c> 本身忽略尾随空格，D208 起由渲染层用哨兵补齐，值语义已统一）、
    /// <b>拼接</b>（<c>||</c> vs <c>CONCAT</c> vs <c>+</c>）。
    /// </para>
    /// <para>
    /// 这里断言的是<b>函数落到真库后的筛选结果</b>，不是 SQL 文本 —— 文本差异由
    /// <c>WaahDBL.Dialect.Tests</c> 的五方言金样覆盖。两边分工不同：那边证明「写对了」，
    /// 这里证明「数据库认」。
    /// </para>
    /// </summary>
    [Collection(ScratchCollection.Name)]
    public class StringTests
    {
        /// <summary>
        /// §9.3 大小写与长度：<c>UPPER(firstname) = 'KEN'</c> 与 <c>LENGTH(lastname) = 5</c>。
        /// <para>
        /// 长度这一条对 <c>LEN</c> / <c>LENGTH</c> 的语义差异很敏感：SQL Server 的 <c>LEN</c>
        /// 不数尾随空格，<c>DATALENGTH</c> 才数字节。自建种子的姓氏没有尾随空格，
        /// 所以三库应当一致 —— 若哪天不一致，就说明实现选错了函数。
        /// </para>
        /// </summary>
        [RealDbTheory]
        [MemberData(nameof(RealDbEngines.Configured), MemberType = typeof(RealDbEngines))]
        public void 字符串_大小写与长度(DbEngine engine)
        {
            using (WaahDBLContext db = RealDbTargets.CreateContext(engine))
            {
                RealDbBusinessScratch.Seed(engine, db);

                var upper = db.From<Person>().Where(p => Sql.Func.Upper(p.FirstName) == "KEN");
                var length = db.From<Person>().Where(p => Sql.Func.Length(p.LastName) == 5);
                var sample = db.From<Person>()
                    .Where(p => Sql.Func.Upper(p.FirstName) == "KEN")
                    .Select(p => p)
                    .OrderBy<Person>(p => new object[] { p.BusinessEntityId })
                    .Take(5);

                // 自建 12 行：firstname='Ken' 只有 id 1；lastname 长度为 5 的是 id 2、7（Adams）。
                Assert.Equal(1L, upper.Count());
                Assert.Equal(2L, length.Count());
                Assert.Equal(
                    "1",
                    ResultWriter.Ids(sample.ToList().Select(x => x.BusinessEntityId)));
            }
        }
    }
}
