using System;
using System.Collections.Generic;
using WaahDBL.Dialect;
using WaahDBL.Metadata;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// 构建期门禁：<b>集合运算两边的结果列结构必须一致</b>（列数 + 列名 + CLR 类型三项全等）。
    /// <para>
    /// <b>为什么需要它</b>：<c>ISetQuery&lt;T&gt;.Union&lt;TResult&gt;(IProjection&lt;TResult&gt;)</c> 里的
    /// <c>TResult</c> 是<b>方法</b>的类型参数，与接收者的 <c>T</c> 无关；C# 又没有「类型参数相等约束」，
    /// 所以 <c>paid.Union(otherShape)</c> <b>编译器会放行</b>。没有这道守卫的话，产物会是一条
    /// 列数/列义对不上的 SQL，直到数据库才报错 —— 而本库的铁律是「构建期否决，不静默错值」。
    /// </para>
    /// <para>
    /// <b>为什么比 SQL 标准更严</b>：标准只要求两个分支列数相同、类型兼容（结果列名取第一个分支）。
    /// 但本库还依赖列名做两件事：① <c>OrderBy</c> 按结果类型绑定派生表列（<c>"sq"."列名"</c>）；
    /// ② 物化按位置 <c>SetValue</c>（列名不同虽不错位，但排序会引用不存在的列）。
    /// 所以列名必须一并校验。
    /// </para>
    /// <para>
    /// <b>★ 判据必须是「投影的真实列」（<see cref="ResultColumn"/>），不是「结果类型的可写属性集」</b>：
    /// 后者是类型级的（<c>TinyProbe</c> 恒有 <c>[Id, LotNo]</c>），与实际渲染的列在「部分投影」下不等价。
    /// 用错判据的后果有两条实测记录：
    /// ① 左 1 列 / 右 2 列时两边属性集都是 <c>[Id, LotNo]</c> ⇒ 放行 ⇒ 数据库报列数不等；
    /// ② 两边各 1 列但列义不同（<c>Id</c> vs <c>lot_no</c>）时属性集仍相同 ⇒ 放行 ⇒ 物化把值写进错误属性。
    /// </para>
    /// <para>
    /// <b>★ 空列清单 = 无法判定 ⇒ 一律否决</b>。旧实现对「两边都是 0 列」直接 <c>return</c>（当作标量放行），
    /// 而匿名类型的可写属性恰好是 0 —— 于是匿名类型的列结构校验<b>整条空转</b>。
    /// 无法判定不是「一致」，把它当一致就是静默放行的入口。
    /// </para>
    /// </summary>
    internal static class SetOperationColumnGuard
    {
        /// <summary>异常上的能力标签。</summary>
        private const string Feature = "集合运算列结构";

        /// <summary>
        /// 校验左右两侧的列结构（两者都是「投影的真实列」，按列序）。
        /// </summary>
        /// <param name="left">左侧结果列。</param>
        /// <param name="right">右侧结果列。</param>
        /// <param name="dialect">目标方言（仅用于报文）。</param>
        internal static void Require(IList<ResultColumn> left, IList<ResultColumn> right, IDialect dialect)
        {
            RequireShapes(left, right, dialect);
        }

        /// <summary>
        /// 校验「当前结果列」与「另一结果类型」的列结构（<c>OrderBy&lt;TResult&gt;</c> 用）。
        /// <para>
        /// ★ 调用方必须先判 <c>typeof(TResult) != typeof(T)</c> 再调本方法 ——
        /// 同一个类型必然一致，跳过可省掉一次反射。
        /// </para>
        /// <para>
        /// 这里对右侧仍按<b>类型</b>取列（用户显式说「按这个类型排」，类型级即是其意图）；
        /// 左侧用投影的真实列，两者在「部分投影」下会如实报出差异。
        /// </para>
        /// </summary>
        /// <param name="left">当前结果列（投影的真实列）。</param>
        /// <param name="resultType">要对照的结果类型。</param>
        /// <param name="dialect">目标方言（仅用于报文）。</param>
        internal static void RequireType(IList<ResultColumn> left, Type resultType, IDialect dialect)
        {
            TableInfo table = ResultTableMetadata.Build(resultType);

            List<ResultColumn> shapes = new List<ResultColumn>(table.Columns.Count);
            for (int i = 0; i < table.Columns.Count; i++)
            {
                shapes.Add(new ResultColumn(table.Columns[i].ColumnName, table.Columns[i].ClrType, i));
            }

            RequireShapes(left, shapes, dialect);
        }

        private static void RequireShapes(
            IList<ResultColumn> left,
            IList<ResultColumn> right,
            IDialect dialect)
        {
            string dialectName = dialect == null ? null : dialect.Name;

            // ★ 无法判定 ≠ 一致。宁可显式拒绝，也不放行一条没人验证过的 SQL。
            if (left == null || left.Count == 0 || right == null || right.Count == 0)
            {
                string unknownSide = (left == null || left.Count == 0) ? "左边" : "右边";
                throw new NotSupportedException(
                    "集合运算的列结构无法判定：" + unknownSide + "没有可用的投影列信息。"
                    + "本库的列结构校验依赖投影绑定表（P28），拿不到它就无法保证「列数/列名/类型」一致。"
                    + "请确认参与集合运算的每一侧都由 .Select(...) 投影产生；"
                    + "若你确实这样写了，请把这条查询报给维护者 —— 这是校验本身的缺陷，不是你的写法问题。",
                    Feature,
                    dialectName,
                    null);
            }

            if (left.Count != right.Count)
            {
                throw new NotSupportedException(
                    "集合运算两边的列数不一致：左边 " + left.Count + " 列（" + Join(left)
                    + "），右边 " + right.Count + " 列（" + Join(right) + "）。"
                    + "SQL 要求集合运算的每个分支列数相同、对应列类型兼容。"
                    + "请把两边投影成同一组列（同一个类型最省事），或去掉多出来/缺少的列。",
                    Feature,
                    dialectName,
                    null);
            }

            for (int i = 0; i < left.Count; i++)
            {
                // 别名缺失（标量表达式投影可能没有别名）时跳过列名比对 ——
                // 那种情况下结果列名由数据库决定，本库不据它绑定任何东西。
                if (left[i].Name != null && right[i].Name != null
                    && !string.Equals(left[i].Name, right[i].Name, StringComparison.Ordinal))
                {
                    throw new NotSupportedException(
                        "集合运算第 " + (i + 1) + " 列的列名不一致：左边是 " + left[i].Describe()
                        + "，右边是 " + right[i].Describe() + "。"
                        + "本库按结果列名绑定 ORDER BY（派生表别名 \"sq\"）并逐位置物化，"
                        + "列名不同会让排序引用到不存在的列。请让两边投影出同名列（用同一类型，或用相同别名）。",
                        Feature,
                        dialectName,
                        null);
                }

                if (left[i].ClrType != right[i].ClrType)
                {
                    throw new NotSupportedException(
                        "集合运算第 " + (i + 1) + " 列的类型不一致：左边是 " + left[i].Describe()
                        + "，右边是 " + right[i].Describe() + "。"
                        + "SQL 要求对应列类型兼容（隐式转换也应由你显式完成，避免库替你做猜测）。"
                        + "请在投影时显式转换（如 Cast/Convert）使两边一致。",
                        Feature,
                        dialectName,
                        null);
                }
            }
        }

        private static string Join(IList<ResultColumn> columns)
        {
            if (columns == null || columns.Count == 0)
            {
                return "无列";
            }

            string text = string.Empty;
            for (int i = 0; i < columns.Count; i++)
            {
                if (i > 0)
                {
                    text += ", ";
                }

                text += columns[i].Describe();
            }

            return text;
        }
    }
}
