using System;
using System.Collections.Generic;
using System.Globalization;

namespace WaahDBL.RealDb.Tests.Infrastructure
{
    /// <summary>
    /// 把结果集压成一行字符串再比对 —— 真库断言统一走这里。
    /// <para>
    /// <b>为什么不逐字段 Assert</b>：一条 SQL 错了，往往几十个字段一起错，逐字段断言会刷出
    /// 几十行失败信息，反而看不出「错在哪个位置」。拼成一行再比，xunit 的 diff 会把
    /// 第一个不同的位置直接标出来。
    /// </para>
    /// <para>
    /// 反过来，<b>长列表不要整串比</b>（几百个 id 拼成的字符串 diff 不可读）——
    /// 那种场景断行数、首尾、去重三件事就够了，见 <c>Select/02-FromJoinTests</c> 的左连接用例。
    /// </para>
    /// </summary>
    internal static class ResultWriter
    {
        /// <summary>整型主键序列，逗号分隔。</summary>
        internal static string Ids(IEnumerable<int> values)
        {
            List<string> parts = new List<string>();
            foreach (int value in values)
            {
                parts.Add(value.ToString(CultureInfo.InvariantCulture));
            }
            return string.Join(",", parts);
        }

        /// <summary>
        /// 金额固定 4 位小数。
        /// <para>
        /// 真库里 <c>money</c> 与 <c>decimal(19,4)</c> 都是 4 位，写成 4 位才看得出
        /// 「第 4 位不同」这类存储类型差异；写成 2 位会把它们掩盖掉。
        /// </para>
        /// </summary>
        internal static string Money(decimal value)
        {
            return value.ToString("0.0000", CultureInfo.InvariantCulture);
        }

        /// <summary>把每一行按 <paramref name="selector"/> 投影成一段，再逗号拼接。</summary>
        internal static string Cells<T>(IEnumerable<T> rows, Func<T, string> selector)
        {
            List<string> parts = new List<string>();
            foreach (T row in rows)
            {
                parts.Add(selector(row));
            }
            return string.Join(",", parts);
        }
    }
}
