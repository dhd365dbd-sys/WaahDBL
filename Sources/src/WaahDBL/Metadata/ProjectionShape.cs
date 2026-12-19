using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;

namespace WaahDBL.Metadata
{
    /// <summary>
    /// 投影结果的<b>物化形状</b>采集：可写属性集、逐位声明类型（D165）。
    /// <para>
    /// <b>为什么单独抽出来</b>：这两段逻辑此前在 <c>QueryBuilder</c> / <c>MultiTableQueryBuilder</c> /
    /// <c>SubQueryJoinBuilder</c> / <c>OutputQuery</c> 各有一份私有副本；集合运算结果上的
    /// <c>Select</c> 是第五条调用点，再复制一份就变成「五份同构、改一处漏四处」。
    /// 本类只提供<b>无状态</b>的采集，不碰翻译与渲染，所以各调用点可以放心共用。
    /// </para>
    /// <para>
    /// ★ 既有四处暂未改过来（改动面与本次目标无关，单独收口更安全）；新代码一律走这里。
    /// </para>
    /// </summary>
    internal static class ProjectionShape
    {
        /// <summary>
        /// 收集类型上 public 可写（有 setter）的实例属性，按声明顺序（<c>MetadataToken</c>）排列。
        /// 物化时按此顺序逐列 <c>SetValue</c>。
        /// </summary>
        /// <param name="type">投影结果类型。</param>
        /// <returns>可写属性表；标量 / 值类型返回 <c>null</c>（走标量出口）。</returns>
        internal static IList<PropertyInfo> WritableProperties(Type type)
        {
            // 值类型 / 标量类型（string、int、decimal、DateTime 等）不是投影容器，返回空。
            // ⚠️ 可空值类型（decimal? / int?）同属标量出口 —— 它没有可写属性，
            //    GetProperties 会返回空表，自然落到空分支，无需特判。
            if (type.IsPrimitive || type.IsEnum || type.IsValueType
                || type == typeof(string) || type == typeof(byte[]))
            {
                return null;
            }

            PropertyInfo[] all = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);

            // 按声明顺序（MetadataToken）排序，保证与投影顺序一致。
            Array.Sort(all, delegate(PropertyInfo a, PropertyInfo b)
            {
                return a.MetadataToken.CompareTo(b.MetadataToken);
            });

            List<PropertyInfo> writable = new List<PropertyInfo>(all.Length);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i].CanWrite && all[i].GetSetMethod() != null)
                {
                    writable.Add(all[i]);
                }
            }

            return writable;
        }

        /// <summary>
        /// 采集投影结果类型里<b>逐位</b>的「用户声明类型」（P27：显式 <c>Select&lt;T, decimal?&gt;</c>
        /// 的可空意图只存在于用户声明里，表达式推断会丢掉它）。
        /// </summary>
        /// <param name="selector">投影 lambda（可为 null）。</param>
        /// <param name="resultType">投影结果类型。</param>
        /// <returns>逐位类型数组；判不出来返回 <c>null</c>。</returns>
        internal static Type[] DeclaredTypes(LambdaExpression selector, Type resultType)
        {
            // ① 单值标量：整个结果类型就是用户声明的类型。
            if (resultType.IsPrimitive || resultType.IsEnum || resultType.IsValueType
                || resultType == typeof(string) || resultType == typeof(byte[]))
            {
                return new Type[] { resultType };
            }

            // ② 匿名类型 / 只读投影：按「参数个数 = 列数」找到构造，逐位取形参类型。
            //    （匿名类型的构造参数类型即属性类型，也就是用户声明侧的类型。）
            ConstructorInfo[] ctors = resultType.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
            for (int i = 0; i < ctors.Length; i++)
            {
                ParameterInfo[] parameters = ctors[i].GetParameters();
                if (parameters.Length == (selector == null ? -1 : CountOutermostItems(selector)))
                {
                    Type[] types = new Type[parameters.Length];
                    for (int j = 0; j < parameters.Length; j++)
                    {
                        types[j] = parameters[j].ParameterType;
                    }

                    return types;
                }
            }

            // ③ 具名类型 + 对象初始化器（MemberInit）：按绑定项顺序取成员类型。
            //    ★ 顺序必须按 Bindings（= SELECT 列序），不能按属性声明序。
            MemberInitExpression memberInitBody = selector == null ? null : selector.Body as MemberInitExpression;
            if (memberInitBody != null)
            {
                Type[] types = new Type[memberInitBody.Bindings.Count];
                for (int i = 0; i < memberInitBody.Bindings.Count; i++)
                {
                    MemberAssignment assignment = memberInitBody.Bindings[i] as MemberAssignment;
                    PropertyInfo property = assignment == null ? null : assignment.Member as PropertyInfo;
                    types[i] = property == null ? null : property.PropertyType;
                }

                return types;
            }

            return null;
        }

        /// <summary>
        /// 估算投影的列数：<c>new { … }</c> 取成员数；否则（单值表达式）算 1。
        /// 仅用于给 <see cref="DeclaredTypes"/> 挑构造函数，不在翻译链路上。
        /// </summary>
        private static int CountOutermostItems(LambdaExpression selector)
        {
            if (selector == null)
            {
                return -1;
            }

            Expression body = selector.Body;
            NewExpression newExpr = body as NewExpression;
            if (newExpr != null)
            {
                return newExpr.Arguments.Count;
            }

            MemberInitExpression memberInit = body as MemberInitExpression;
            if (memberInit != null)
            {
                return memberInit.Bindings.Count;
            }

            return 1;
        }
    }
}
