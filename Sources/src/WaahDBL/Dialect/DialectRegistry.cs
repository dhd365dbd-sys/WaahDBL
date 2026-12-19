using System;
using System.Collections.Concurrent;

namespace WaahDBL.Dialect
{
    /// <summary>
    /// 方言注册表。核心包在这里持有方言，但**不知道任何具体方言**——
    /// provider 包负责把自己注册进来（D38：核心包 0 方言 if）。
    /// </summary>
    public static class DialectRegistry
    {
        private static readonly ConcurrentDictionary<string, IDialect> Registered =
            new ConcurrentDictionary<string, IDialect>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 注册方言。同名重复注册按"后者覆盖"处理（幂等），便于热重启场景。
        /// </summary>
        /// <param name="dialect">方言实例（应为无状态单例）。</param>
        public static void Register(IDialect dialect)
        {
            if (dialect == null)
            {
                throw new ArgumentNullException("dialect");
            }

            if (string.IsNullOrEmpty(dialect.Name))
            {
                throw new ArgumentException("方言名不能为空。", "dialect");
            }

            Registered[dialect.Name] = dialect;
        }

        /// <summary>
        /// 按名查方言。
        /// </summary>
        /// <param name="name">方言名（大小写不敏感）。</param>
        /// <param name="dialect">查到的方言。</param>
        /// <returns>查到返回 true。</returns>
        public static bool TryResolve(string name, out IDialect dialect)
        {
            if (string.IsNullOrEmpty(name))
            {
                dialect = null;
                return false;
            }

            return Registered.TryGetValue(name, out dialect);
        }

        /// <summary>
        /// 按名取方言，取不到则抛（不静默退化成某个默认方言——静默挑默认方言会让
        /// "配置写错"表现为"SQL 语法在某库上不认"，排查成本极高）。
        /// </summary>
        /// <param name="name">方言名。</param>
        /// <returns>方言实例。</returns>
        public static IDialect Resolve(string name)
        {
            IDialect dialect;
            if (!TryResolve(name, out dialect))
            {
                throw new ArgumentException(
                    "未注册的方言名 [" + name + "]。请确认已引用对应 provider 包并在启动时调用其 Register()。"
                    + "当前已注册：" + DescribeRegistered(),
                    "name");
            }

            return dialect;
        }

        /// <summary>
        /// 清空注册表。仅测试用。
        /// </summary>
        public static void Clear()
        {
            Registered.Clear();
        }

        private static string DescribeRegistered()
        {
            if (Registered.IsEmpty)
            {
                return "(空)";
            }

            return string.Join(", ", Registered.Keys);
        }
    }
}
