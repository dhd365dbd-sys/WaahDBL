using System;
using System.Collections.Generic;
using System.Reflection;

namespace WaahDBL.Routing
{
    /// <summary>
    /// <b>路由上下文基类</b>（D288）—— <b>继承是可选的</b>，继承只为诊断方便。
    /// <para>
    /// 你要路由的维度由<b>你自己</b>决定：工厂、客户、机型、系统，或者它们的任意组合。
    /// 只要定义一个普通的类即可（框架不要求任何特定字段）：
    /// </para>
    /// <code>
    /// // 单维度
    /// public sealed class FactoryScope
    /// {
    ///     public string Factory { get; set; }
    /// }
    ///
    /// // 组合维度
    /// public sealed class CustomerMachineScope
    /// {
    ///     public string Customer { get; set; }
    ///     public string MachineModel { get; set; }
    /// }
    /// </code>
    /// <para>
    /// <b>为什么用"普通类"而不是"字符串键值袋"</b>：字符串键的拼写错误只在运行时暴露
    /// （而且往往是"落到默认库"这种静默错）。强类型 scope 让 <c>SetRoute</c> 与策略的
    /// <c>ResolveGroup</c> 在<b>编译期</b>就对齐。
    /// </para>
    /// </summary>
    public abstract class RoutingScope
    {
        /// <summary>
        /// 供日志 / AOP 诊断的一行描述。
        /// <para>默认实现反射所有公开属性；有特殊需求可以重写。</para>
        /// </summary>
        public virtual string Describe()
        {
            List<string> parts = new List<string>();

            PropertyInfo[] properties = GetType().GetProperties(
                BindingFlags.Public | BindingFlags.Instance);

            for (int i = 0; i < properties.Length; i++)
            {
                PropertyInfo p = properties[i];
                if (!p.CanRead || p.GetIndexParameters().Length != 0)
                {
                    continue;
                }

                object value;
                try
                {
                    value = p.GetValue(this, null);
                }
                catch
                {
                    value = "?";
                }

                parts.Add(p.Name + "=" + (value == null ? "null" : value.ToString()));
            }

            return parts.Count == 0 ? GetType().Name : string.Join(", ", parts);
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return Describe();
        }
    }
}
