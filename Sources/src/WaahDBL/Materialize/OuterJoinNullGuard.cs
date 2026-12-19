using System;
using System.Collections.Generic;
using System.Data;
using System.Reflection;
using WaahDBL.SqlNode;

namespace WaahDBL.Materialize
{
    /// <summary>
    /// NULL → 非空值类型守卫（P25 建，P26 定调 + 补覆盖面）：
    /// 执行 SQL 后从 reader 里真的读到 <c>DBNull</c>、而目标成员是<b>非空值类型</b>
    /// ⇒ 立即抛，不让它静默变成 <c>default</c>。
    /// <para>
    /// <b>★ 定责（用户拍板，2026-09-22）</b>：这是<b>调用方的模型写错了</b>，不是 ORM 的缺陷。
    /// ORM 只负责「把数据库里的值如实搬到 CLR 对象上」这个能力；
    /// 至于「这列可能为 NULL，所以成员该不该声明成 <c>int?</c>」，是使用者对自己数据模型的判断。
    /// <br/>
    /// 用户原话：「<i>这个程序员自己写错，不能怪到 ORM，我们只提供功能，他没写好不代表是 ORM 的问题。
    /// 对我来说，nullable 赋值 <c>default(类型)</c>，本身就是 bug，不能代表真正的数据。</i>」
    /// <br/>
    /// 所以本守卫的定位是<b>把错误显式化</b>，而不是替用户"兜住"：
    /// 它不会替你把 NULL 变成 0，也不会替你猜一个默认值 —— 它只在你写错模型时当场告诉你，
    /// 让你在<b>能改的地方</b>（模型声明 / SQL 投影）改，而不是让 <c>0</c> 混进业务判断。
    /// </para>
    /// <para>
    /// <b>为什么不拦会丢数据</b>：<c>LEFT JOIN</c> 让右表整行不存在时，该侧所有列都是 NULL。
    /// 物化层遇到 NULL 只能「跳过赋值 / 传 null 给构造函数」，而
    /// <list type="bullet">
    /// <item>值类型形参收到 <c>null</c> ⇒ 反射 <c>Invoke</c> 把它拆箱成 <c>default(T)</c>；</item>
    /// <item>DTO 属性走 <c>continue</c> ⇒ 保持 <c>default(T)</c>。</item>
    /// </list>
    /// 两条路径都<b>不报错地</b>把 NULL 变成 <c>0</c> / <c>0001-01-01</c> / <c>false</c> / <c>Guid.Empty</c>。
    /// 对金额、数量、库存这类字段，<c>0</c> 是<b>能直接进业务判断的假数据</b>。
    /// </para>
    /// <para>
    /// <b>★ 为什么判在物化期而不是构建期（用户拍板，2026-09-22）</b>：
    /// 构建期判只能靠「JOIN 类型 + 成员类型」<b>预测</b>哪一列可能为 NULL，
    /// 而渲染金样测试（五方言对照等）只调 <c>ToRendered()</c>、根本不做物化，
    /// 却被这条预测式守卫拦下 —— 一次性误伤 28 条纯渲染用例，
    /// 且它们要改的只是「测试模型的类型声明」，与它们要验证的 SQL 形状无关。
    /// <br/>
    /// 改成<b>按事实判</b>：只有真的从 reader 里读出 <c>DBNull</c>、
    /// 而目标成员是非空值类型时，才抛。好处是
    /// <list type="number">
    /// <item>渲染路径（<c>ToRendered</c> / <c>ToRendered</c>）<b>零影响</b>，纯渲染测试不用改；</item>
    /// <item>抛的是<b>确凿事实</b>（「这一行的这一列就是 NULL」），不是预测，用户无法反驳；</item>
    /// <item>不需要「测试模型是否诚实标注可空性」这种元问题。</item>
    /// </list>
    /// </para>
    /// <para>
    /// <b>代价（必须知道）</b>：判定依赖<b>真实数据</b> ⇒ 同样的投影，库里没有 NULL 时不抛、
    /// 有 NULL 时才抛。也就是说它<b>不是确定性守卫</b>，而是「数据触发的止损」。
    /// 想提前发现问题，仍应把成员声明成可空类型（<c>decimal?</c>）——
    /// 那既是自我文档，也让 NULL 如实流到业务层。
    /// </para>
    /// <para>
    /// <b>NULL 在哪一侧由 JOIN 类型决定</b>（本守卫据此给出可操作的错误消息）：
    /// <list type="table">
    /// <item><term><c>LEFT JOIN</c> / <c>LEFT JOIN 子查询</c> / <c>OUTER APPLY</c></term><description>右表可能整体缺失 ⇒ <b>右侧</b>列可空</description></item>
    /// <item><term><c>RIGHT JOIN</c></term><description>左表可能整体缺失 ⇒ <b>左侧</b>列可空</description></item>
    /// <item><term><c>FULL JOIN</c></term><description>两侧都可能缺失 ⇒ <b>两侧</b>列均可空</description></item>
    /// <item><term><c>INNER</c> / <c>CROSS JOIN</c> / <c>CROSS APPLY</c></term><description>两侧都存在 ⇒ 该列不因 JOIN 而 NULL</description></item>
    /// </list>
    /// </para>
    /// </summary>
    internal static class OuterJoinNullGuard
    {
        /// <summary>
        /// 物化单列时的守卫：该列值为 NULL，而目标成员是<b>非空值类型</b> ⇒ 抛。
        /// <para>
        /// 调用点（P26 建齐、<b>P32 补完</b>，全部在物化期、全部在 <c>IsDBNull</c> 成立之后）：
        /// <list type="number">
        /// <item><c>ProjectionBuilder.ReadOne</c> 匿名类型分支（构造参数）</item>
        /// <item><c>ProjectionBuilder.ReadOne</c> DTO 分支（逐属性 set）</item>
        /// <item><c>EntityReader.ReadCurrent</c> 默认投影（<c>db.From&lt;T&gt;().ToList()</c>）——
        /// 历史改名（原 <c>ReadOne</c>）没跟上文档，P37 更正</item>
        /// <item><c>OutputQuery.ReadOne</c> 匿名类型分支（构造参数）</item>
        /// <item><c>OutputQuery.ReadOne</c> DTO 分支（逐属性 set）—— 以上前 5 处传 <see cref="SelectNode"/> 以给出「哪张表可空」的上下文</item>
        /// <item>★ <b>P32</b> <c>SetOperationBuilder.ReadOne</c> DTO 分支（<b>集合运算</b>之后的独立物化器）</item>
        /// <item>★ <b>P32</b> <c>NativeSql.MapByReflection</c>（原生 SQL / 存储过程结果集的<b>按列名</b>反射映射）</item>
        /// </list>
        /// 后两处无投影列表可按下标定位（前者集合运算结果没有 JOIN 上下文、后者按列名而非按下标映射）
        /// 故 <c>node</c> 传 <c>null</c>；DML OUTPUT 那几处同理（DML 无 JOIN，不会因外连接产生 NULL）。
        /// </para>
        /// <para>
        /// ★ <b>P32 的教训</b>：这个守卫的「覆盖面」不是靠设计一次想全的 —— P26 收口了 4 处、
        /// P27 补了标量出口、P32 又补上 2 处，每一次都是顺着「还有没有别的路径把 NULL 变成 default？」
        /// 逐条走物化路径找出来的。<b>新增任何「reader → CLR 对象」的物化路径时，必须同步问一遍这个问题。</b>
        /// </para>
        /// <para>
        /// <b>本守卫与外连接无关</b>：表名叫 <c>OuterJoinNullGuard</c> 是历史原因 ——
        /// 外连接是最常见的成因，但不是唯一成因（可空列、聚合空集、CAST 失败、
        /// OUTPUT 的 inserted/deleted 都可能给 NULL）。判据只有
        /// 「读到 DBNull ∧ 目标非空值类型」，不看 SQL 形状。
        /// </para>
        /// </summary>
        /// <param name="node">投影语句节点（用于取 JOIN 类型、列别名，拼装可操作的错误消息）。可为 null。</param>
        /// <param name="itemIndex">该列在投影里的下标（对应 <c>node.Items</c>）。</param>
        /// <param name="memberName">目标成员名（属性名 / 构造参数名）。</param>
        /// <param name="memberType">目标成员类型。</param>
        /// <param name="dialectName">方言名（仅用于错误消息）。</param>
        /// <exception cref="NotSupportedException">该列值为 NULL 且成员类型是非空值类型。</exception>
        internal static void ThrowIfNullIntoNonNullable(
            SelectNode node,
            int itemIndex,
            string memberName,
            Type memberType,
            string dialectName)
        {
            if (memberType == null)
            {
                return;
            }

            Type naked = StripNullable(memberType);
            if (naked == null || !IsNonNullableValueType(memberType, naked))
            {
                // 可空值类型 / 引用类型 / object：能如实表达 NULL，放行。
                return;
            }

            // 到这里说明「NULL 要进非空值类型」已经成立，接下来只为把消息写准而取上下文。
            string alias = null;
            string sourceColumn = null;
            if (node != null && node.Items != null
                && itemIndex >= 0 && itemIndex < node.Items.Count)
            {
                SelectItem item = node.Items[itemIndex];
                alias = FindColumnAlias(item);
                sourceColumn = FindSourceColumn(item);
            }

            string origin = string.IsNullOrEmpty(alias)
                ? "该列"
                : alias + "." + (string.IsNullOrEmpty(sourceColumn) ? "列" : sourceColumn);

            throw new NotSupportedException(
                BuildMessage(origin, memberName, naked, CollectRiskyAliases(node), dialectName),
                "Select",
                dialectName,
                null);
        }

        /// <summary>
        /// 标量出口的守卫（P27）：<c>ExecuteScalar</c> 拿回 <c>DBNull</c>（或 <c>null</c>），
        /// 而目标类型是<b>非空值类型</b> ⇒ 抛。
        /// <para>
        /// 与 <see cref="ThrowIfNullIntoNonNullable"/> 的关系：判据完全一样
        /// （「读到的就是 NULL ∧ 目标非空值类型」），差别只在于<b>没有</b>投影列表可按下标定位，
        /// 所以取不到「哪一列 → 哪个成员」的上下文，消息只报<b>目标类型</b>。
        /// </para>
        /// <para>
        /// 调用点（<b>P32 补完</b>）：
        /// <list type="number">
        /// <item><c>ProjectionBuilder.ToScalar</c>（P27）</item>
        /// <item><c>QueryBuilder.ToScalar</c> / <c>QueryBuilder.ToScalarAsync</c>（P27）</item>
        /// <item><c>SetOperationBuilder.ReadOne</c> 标量分支（P27）</item>
        /// <item><c>NativeSql.Scalar</c> / <c>NativeSql.ScalarAsync</c>（P27）</item>
        /// <item>★ <b>P32</b> <c>OutputQuery.ToScalar</c>（DML OUTPUT 的标量出口）</item>
        /// <item>★ <b>P32</b> <c>OutputQuery.ReadOne</c> 标量分支（单列 OUTPUT 投影）</item>
        /// <item>★ <b>P32</b> <c>ProcBuilder.ExecuteWithOutput</c>（存储过程 OUT 参数，<paramref name="methodShape"/> = false）</item>
        /// </list>
        /// </para>
        /// <para>
        /// <b>★ 为什么标量也要拦（用户拍板，2026-09-22）</b>：
        /// 「<i>直接抛异常，返回 DbNull.Value 就该抛。除非我们也有 DefaultIfEmpty，
        /// 类似于 EntityFramework 的这种功能。</i>」
        /// <br/>
        /// 原先标量出口一律 <c>return default(T)</c> —— 单列投影
        /// <c>Select(x =&gt; x.Amount)</c> 读到 NULL 时会静默得 <c>0</c>，
        /// 与 DTO 成员的情况<b>是同一个缺陷</b>，只是发生在单值形态上。
        /// <br/>
        /// <b>⚠️ 本守卫不覆盖聚合出口</b>：<c>Sum/Average/Min/Max</c> 在「全 NULL 输入」时
        /// SQL 本就返回 NULL（SQL 标准语义），把它们折成 <c>0m</c> 是**有意的聚合语义**，
        /// 不是「NULL 往非空类型里塞」。要改那种行为需先引入 EF Core 式的
        /// <c>Sum(selector)</c> + <c>??</c> 组合 API，与标量投影不是同一件事。
        /// </para>
        /// <para>
        /// <b>⚠️ 也无法用 <c>DefaultIfEmpty</c> 豁免</b>：与 <see cref="ThrowIfNullIntoNonNullable"/>
        /// 同理，<c>DefaultIfEmpty</c> 只改「有没有行」，不改「列本身是不是 NULL」。
        /// 真正的出路仍是把目标类型声明成可空（<c>int?</c>）—— 那本身就是「允许为空」的显式声明。
        /// </para>
        /// </summary>
        /// <param name="raw">驱动返回值（<c>null</c> 或 <see cref="DBNull"/>）。</param>
        /// <param name="targetType">标量出口的目标类型。</param>
        /// <param name="origin">出口名（如 <c>ToScalar</c> / <c>SqlScalar</c>），用于消息定位。</param>
        /// <param name="dialectName">方言名（仅用于错误消息），可为 null。</param>
        /// <param name="methodShape">
        /// <paramref name="origin"/> 是不是<b>方法名</b>形态（默认 <c>true</c> ⇒ 消息里补一对 <c>()</c>）。
        /// <para>
        /// <b>为什么需要它（P32）</b>：本守卫最初只服务「方法形态的标量出口」，消息模板写死了
        /// <c>origin + "()"</c>。但存储过程 OUT 参数（<c>ExecuteWithOutput</c>）也是一个「读到 NULL
        /// 却可能返回 default 的标量出口」，而它的 origin 是「存储过程 OUT 参数 @Ret」这种
        /// <b>名词短语</b>，补上 <c>()</c> 会变成「存储过程 OUT 参数 @Ret()返回的 NULL」——反而更难读。
        /// 故给一个开关，按 origin 的形态决定要不要加括号，而不是为了迁就模板把 origin 改写成方法名
        /// （那样会丢掉 OUT 参数名这个最有用的定位信息）。
        /// </para>
        /// </param>
        /// <exception cref="NotSupportedException">返回值是 NULL 且目标类型是非空值类型。</exception>
        internal static void ThrowIfScalarNullIntoNonNullable(
            object raw,
            Type targetType,
            string origin,
            string dialectName,
            bool methodShape = true)
        {
            if (raw != null && raw != DBNull.Value)
            {
                return;
            }

            if (targetType == null)
            {
                return;
            }

            Type naked = StripNullable(targetType);
            if (naked == null || !IsNonNullableValueType(targetType, naked))
            {
                // 可空值类型 / 引用类型 / object：能如实表达 NULL，放行。
                return;
            }

            throw new NotSupportedException(
                BuildScalarMessage(origin, naked, dialectName, methodShape),
                "Select",
                dialectName,
                null);
        }

        /// <summary>拼装标量出口的错误消息（拿不到列名，只报目标类型与出路）。</summary>
        private static string BuildScalarMessage(string origin, Type naked, string dialectName, bool methodShape)
        {
            string friendly = GetFriendlyName(naked);
            string where = string.IsNullOrEmpty(origin)
                ? "标量查询"
                : (methodShape ? origin + "()" : origin);

            System.Text.StringBuilder message = new System.Text.StringBuilder();
            message.Append(where).Append("返回的 NULL 无法装进非空值类型（").Append(friendly).Append("）。");
            message.Append("该列实际值为 NULL，而 NULL 落到非空值类型会被静默变成 ");
            message.Append(GetDefaultText(naked));
            message.Append(" —— 金额、数量、库存这类字段会变成能进业务判断的假数据，");
            message.Append("所以这里直接抛，不静默降级。");

            message.Append("这不是 ORM 的限制：目标类型的声明与数据的实际可空性不一致。");

            message.Append("★ 还有一类常见成因：这一列若是**聚合**（SUM / AVG / MIN / MAX / STRING_AGG），"
                + "它在**空集或全 NULL 的组**上按 SQL 定义就返回 NULL —— 那不是数据缺失，而是「没有可聚合的值」。");

            message.Append("两条出路：");
            message.Append("① 把目标类型改成可空类型（").Append(friendly);
            message.Append("?），NULL 会如实物化成 null；");
            message.Append("② 若业务上「空」确实等价于某个默认值，在 SQL 里显式兜底：");
            message.Append(GetCoalesceHint("该列", naked)).Append("。");
            message.Append("（标量出口拿不到列名 —— 需要精确定位列与成员时，请改用显式投影，");
            message.Append("那里会告诉你是哪一列 → 哪个成员。）");
            message.Append(GetCapabilityNote(dialectName));

            return message.ToString();
        }

        /// <summary>
        /// 收集「外连接中会整体缺失、因而其列可能为 NULL」的表别名（仅用于错误消息的可操作性）。
        /// </summary>
        private static List<string> CollectRiskyAliases(SelectNode node)
        {
            if (node == null || node.From == null)
            {
                return new List<string>();
            }

            IList<JoinNode> joins = node.From.Joins;
            if (joins == null || joins.Count == 0)
            {
                return new List<string>();
            }

            List<string> risky = new List<string>();
            bool leftRisky = false;

            for (int i = 0; i < joins.Count; i++)
            {
                JoinNode join = joins[i];
                if (join == null)
                {
                    continue;
                }

                switch (join.Type)
                {
                    case JoinType.Left:
                    case JoinType.OuterApply:
                        AddAliasName(risky, join.Target == null ? null : join.Target.Alias);
                        break;

                    case JoinType.Right:
                        // RIGHT JOIN 保留右表，未匹配的**左表**变 NULL。
                        leftRisky = true;
                        break;

                    case JoinType.Full:
                        // FULL JOIN 两侧都可能缺失。
                        AddAliasName(risky, join.Target == null ? null : join.Target.Alias);
                        leftRisky = true;
                        break;

                    default:
                        // Inner / Cross / CrossApply：两侧都必然存在。
                        break;
                }
            }

            if (leftRisky)
            {
                AddAliasName(risky, node.From.Alias);
            }

            return risky;
        }

        private static void AddAliasName(List<string> risky, string alias)
        {
            if (string.IsNullOrEmpty(alias))
            {
                return;
            }

            if (!risky.Contains(alias))
            {
                risky.Add(alias);
            }
        }

        /// <summary>
        /// 从投影项表达式里取出「表别名」。
        /// <para>
        /// 只有 <see cref="ColumnNode"/> 形态的投影项才带别名 —— 函数调用、算术表达式、
        /// 常量等一律返回 null（它们的可空性由 SQL 语义另行决定，不在本守卫判定范围内）。
        /// </para>
        /// </summary>
        private static string FindColumnAlias(SelectItem item)
        {
            if (item == null)
            {
                return null;
            }

            ColumnNode column = item.Expression as ColumnNode;
            if (column != null)
            {
                return column.Alias;
            }

            // V67：布尔列取反后是个 BooleanValueNode，别名藏在它包的那一列上。
            // 不往下钻的话 `BFlag = !b.Flag` 这类投影会被当成「不带别名的表达式」，
            // LEFT JOIN 收到 NULL 时就不再报错——静默放过一整类错误。
            BooleanValueNode booleanValue = item.Expression as BooleanValueNode;
            return booleanValue == null ? null : booleanValue.Operand.Alias;
        }

        /// <summary>
        /// 从投影项表达式里取出「源列名」（如 <c>b.Id</c> 的 <c>Id</c>）。
        /// <para>
        /// 与 <see cref="SelectItem.Alias"/> 的区别：后者是<b>结果集列名</b>
        /// （<c>BId = b.Id</c> 时是 <c>BId</c>），用户拿它回原文里找是找不到的。
        /// 错误消息必须给<b>源列</b>，否则用户对不上号。
        /// </para>
        /// </summary>
        private static string FindSourceColumn(SelectItem item)
        {
            if (item == null)
            {
                return null;
            }

            ColumnNode column = item.Expression as ColumnNode;
            if (column != null)
            {
                return column.ColumnName;
            }

            BooleanValueNode booleanValue = item.Expression as BooleanValueNode;
            return booleanValue == null ? null : booleanValue.Operand.ColumnName;
        }

        /// <summary>去掉 <c>Nullable&lt;T&gt;</c> 外壳，返回底层类型。</summary>
        private static Type StripNullable(Type type)
        {
            Type underlying = Nullable.GetUnderlyingType(type);
            return underlying ?? type;
        }

        /// <summary>
        /// 判断该成员类型是否是「收到 NULL 会静默变 default 的值类型」。
        /// <para>
        /// 可空值类型（<c>int?</c>）、引用类型（<c>string</c>/<c>byte[]</c>）、
        /// 以及 <c>object</c> 一律放行 —— 它们能如实表达 NULL。
        /// </para>
        /// </summary>
        private static bool IsNonNullableValueType(Type memberType, Type naked)
        {
            if (memberType != naked)
            {
                // 可空值类型：Nullable.GetUnderlyingType 非 null ⇒ 原本就是 T?。
                return false;
            }

            return naked.IsValueType;
        }

        /// <summary>
        /// 拼装错误消息：点明是哪一列、变成了什么，并给出可操作的改法。
        /// <para>
        /// 消息的三段结构（P26 定调）：
        /// ① <b>事实</b> —— 哪个成员、什么类型、该列实际读到 NULL；
        /// ② <b>为什么不放过</b> —— NULL 落到非空值类型会被静默变 default，那是假数据；
        /// ③ <b>改法</b> —— 三条出路（改可空 / COALESCE 兜底 / 改成 INNER JOIN）。
        /// 归责句明确写「模型声明与数据实际可空性不一致」，不让用户以为这是 ORM 的锅。
        /// </para>
        /// </summary>
        private static string BuildMessage(
            string origin,
            string memberName,
            Type naked,
            IList<string> riskyAliases,
            string dialectName)
        {
            string friendly = GetFriendlyName(naked);
            string target = origin + " → " + memberName + "（" + friendly + "）";

            System.Text.StringBuilder message = new System.Text.StringBuilder();
            message.Append("查询返回的 NULL 无法装进非空值类型成员：").Append(target).Append("。");
            message.Append("该列实际值为 NULL，而 NULL 落到非空值类型会被静默变成 ");
            message.Append(GetDefaultText(naked));
            message.Append(" —— 金额、数量、库存这类字段会变成能进业务判断的假数据，");
            message.Append("所以这里直接抛，不静默降级。");

            message.Append("这不是 ORM 的限制：模型的类型声明与数据的实际可空性不一致，");
            message.Append("成员声明成非空值类型就等于承诺「这列永远有值」，而数据没守住这个承诺。");

            message.Append("★ 还有一类常见成因：这一列若是**聚合**（SUM / AVG / MIN / MAX / STRING_AGG），"
                + "它在**空集或全 NULL 的组**上按 SQL 定义就返回 NULL —— 那不是数据缺失，而是「没有可聚合的值」。");

            if (riskyAliases != null && riskyAliases.Count > 0)
            {
                message.Append("该列来自外连接（LEFT/RIGHT/FULL JOIN、OUTER APPLY）的");
                message.Append("可空侧，可能为 NULL 的表别名：");
                message.Append(string.Join("、", ToArray(riskyAliases)));
                message.Append("。");
            }

            message.Append("三条出路：");
            message.Append("① 把该成员改成可空类型（").Append(friendly);
            message.Append("?），NULL 会如实物化成 null；");
            message.Append("② 用 COALESCE 给默认值（").Append(GetCoalesceHint(origin, naked)).Append("）；");
            message.Append("③ 若该行本不该缺失，把外连接改成 INNER JOIN。");
            message.Append(GetCapabilityNote(dialectName));

            return message.ToString();
        }

        private static string[] ToArray(IList<string> list)
        {
            string[] array = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                array[i] = list[i];
            }

            return array;
        }

        /// <summary>把 CLR 类型名转成用户眼熟的说法。</summary>
        private static string GetFriendlyName(Type naked)
        {
            if (naked == typeof(int)) { return "int"; }
            if (naked == typeof(long)) { return "long"; }
            if (naked == typeof(short)) { return "short"; }
            if (naked == typeof(byte)) { return "byte"; }
            if (naked == typeof(decimal)) { return "decimal"; }
            if (naked == typeof(double)) { return "double"; }
            if (naked == typeof(float)) { return "float"; }
            if (naked == typeof(bool)) { return "bool"; }
            if (naked == typeof(DateTime)) { return "DateTime"; }
            if (naked == typeof(Guid)) { return "Guid"; }
            if (naked == typeof(TimeSpan)) { return "TimeSpan"; }
            if (naked == typeof(char)) { return "char"; }

            return naked.Name;
        }

        /// <summary>该类型收到 NULL 后「静默变成」的那个值，用文字说清。</summary>
        private static string GetDefaultText(Type naked)
        {
            if (naked == typeof(bool)) { return "false"; }
            if (naked == typeof(DateTime)) { return "0001-01-01"; }
            if (naked == typeof(Guid)) { return "全零 Guid"; }
            if (naked == typeof(TimeSpan)) { return "00:00:00"; }
            if (naked == typeof(char)) { return "\\0"; }

            return "0";
        }

        /// <summary>给 COALESCE 出路一句可直接照抄的提示。</summary>
        private static string GetCoalesceHint(string origin, Type naked)
        {
            if (naked == typeof(DateTime))
            {
                return "如 Sql.Func.Coalesce(" + origin + ", Sql.Func.Cast(\"2000-01-01\").As<DateTime>())";
            }

            if (naked == typeof(bool) || naked == typeof(Guid) || naked == typeof(TimeSpan)
                || naked == typeof(char))
            {
                // 这几种没有通用的字面量形态，直接指向出路①。
                return "该类型无通用字面量，建议直接改用可空类型（" + GetFriendlyName(naked) + "?）";
            }

            return "如 Sql.Func.Coalesce(" + origin + ", 0)";
        }

        private static string GetCapabilityNote(string dialectName)
        {
            return string.IsNullOrEmpty(dialectName)
                ? string.Empty
                : "（当前方言：" + dialectName + "）";
        }
    }
}
