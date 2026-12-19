using System;
using WaahDBL;
using Xunit;

namespace WaahDBL.Core.Tests
{
    /// <summary>
    /// <b>时长（<c>TimeSpan</c>）的文本载体：ticks 的十进制文本也要能读回</b>（P37）。
    /// <para>
    /// 本库的 TimeSpan 约定载体是 ticks（SQL Server bigint / SQLite INTEGER / Oracle NUMBER）。
    /// 用户把列声明成 TEXT（SQLite 上很自然）时，落库的就是 <c>"54000000000"</c> 这样的文本 ——
    /// 而 <c>TimeSpan.Parse</c> 会因「分钟分量超出 24 小时」抛 <c>OverflowException</c>，
    /// 明明是一个完全合法的时长（1.5 小时）。
    /// </para>
    /// <para>
    /// 真库用例见 <c>16-ParameterBinding/03-TimeSpanTextCarrierTests</c>（SQLite 的 TEXT 列）。
    /// </para>
    /// </summary>
    public class TimeSpanTextCarrierTests
    {
        /// <summary>ticks 的十进制文本 ⇒ 正确的时长。</summary>
        [Fact]
        public void ticks文本_能读回时长()
        {
            object value = WaahDBL.Materialize.EntityReader.CoerceScalar(
                TimeSpan.FromHours(1.5).Ticks.ToString(), typeof(TimeSpan));

            Assert.Equal(TimeSpan.FromHours(1.5), value);
        }

        /// <summary>负时长的 ticks 文本（前导负号）同样要认。</summary>
        [Fact]
        public void 负ticks文本_能读回()
        {
            object value = WaahDBL.Materialize.EntityReader.CoerceScalar(
                TimeSpan.FromMinutes(-90).Ticks.ToString(), typeof(TimeSpan));

            Assert.Equal(TimeSpan.FromMinutes(-90), value);
        }

        /// <summary>
        /// 常规文本形态（<c>"01:30:00"</c>）不能被 ticks 分支挤掉 —— 非纯数字必须退回
        /// <see cref="TimeSpan.Parse(string)"/>。
        /// </summary>
        [Fact]
        public void 常规时长文本_仍走Parse()
        {
            object value = WaahDBL.Materialize.EntityReader.CoerceScalar("01:30:00", typeof(TimeSpan));

            Assert.Equal(TimeSpan.FromMinutes(90), value);
        }

        /// <summary>跨天大时长（30 天）：<c>TimeSpan.Parse</c> 根本表示不了这种文本，ticks 才行。</summary>
        [Fact]
        public void 跨天大时长_ticks文本()
        {
            TimeSpan expected = TimeSpan.FromDays(30) + TimeSpan.FromMilliseconds(123);

            object value = WaahDBL.Materialize.EntityReader.CoerceScalar(
                expected.Ticks.ToString(), typeof(TimeSpan));

            Assert.Equal(expected, value);
        }
    }
}
