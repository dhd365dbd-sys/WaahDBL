using System;
using System.Data.Common;
using WaahDBL.Dialect;

namespace WaahDBL.Expressions
{
    /// <summary>
    /// 连接期门禁：服务端版本低于方言声明的最低版本时<b>立刻抛</b>（D164）。
    /// <para>
    /// 只在<b>连接刚打开</b>时跑一次（<c>WaahDBLContext.EnsureConnection</c>），
    /// 纯渲染路径（<c>ToRendered</c>）不连库、不触发，因此渲染产物与实例版本无关 ——
    /// 这正是「不让渲染结果随环境漂移」的要求。
    /// </para>
    /// <para>
    /// ★ <b>解析失败一律放行</b>：<see cref="DbConnection.ServerVersion"/> 的格式由驱动决定
    /// （SQL Server "16.00.1000"、MySQL "8.0.32"、Oracle "19.0.0.0.0"…）。
    /// 拿不到或解析不出「可比版本」时<b>不阻塞</b> —— 一道防误杀的门禁，不该因为版本串长得奇怪
    /// 就把正常环境拦下来。真正会失败的地方（语法错）仍会以数据库的原生报错暴露。
    /// </para>
    /// </summary>
    internal static class ServerVersionGuard
    {
        /// <summary>异常上的能力标签。</summary>
        private const string Feature = "服务端最低版本";

        /// <summary>
        /// 校验连接的服务端版本；不满足时抛 <see cref="NotSupportedException"/>。
        /// </summary>
        /// <param name="connection">已打开的连接（<see cref="DbConnection.ServerVersion"/> 需可用）。</param>
        /// <param name="dialect">目标方言；未实现 <see cref="IMinimumServerVersionDialect"/> 则不检查。</param>
        internal static void Require(DbConnection connection, IDialect dialect)
        {
            if (connection == null || dialect == null)
            {
                return;
            }

            IMinimumServerVersionDialect declared = dialect as IMinimumServerVersionDialect;
            if (declared == null)
            {
                return;
            }

            RequireCore(connection, dialect.Name, declared.MinimumServerVersion, declared.ServerVersionRequirement);
        }

        /// <summary>
        /// 校验逻辑本体（与方言解耦，便于单测直接喂版本串）。
        /// </summary>
        /// <param name="connection">已打开的连接。</param>
        /// <param name="dialectName">方言名（仅用于报文）。</param>
        /// <param name="minimum">最低版本；<c>null</c> = 不限制。</param>
        /// <param name="requirement">版本要求的理由（拼进报文）。</param>
        internal static void RequireCore(
            DbConnection connection,
            string dialectName,
            Version minimum,
            string requirement)
        {
            if (connection == null || minimum == null)
            {
                return;
            }

            string raw = null;
            Version actual;
            try
            {
                raw = connection.ServerVersion;
            }
            catch
            {
                // 个别驱动在未打开/不支持时抛 —— 拿不到就不检查（见类注释「防误杀」）。
                return;
            }

            if (!TryParse(raw, out actual))
            {
                return;
            }

            if (actual >= minimum)
            {
                return;
            }

            string name = string.IsNullOrEmpty(dialectName) ? "目标方言" : dialectName;

            throw new NotSupportedException(
                name + " 服务端版本过低：本库要求 "
                + minimum + " 及以上，当前连接报告的是 " + raw + "。"
                + "原因：" + (requirement ?? "本方言的 SQL 形态依赖更高的服务端版本") + "。"
                + "本库刻意不生成 ROW_NUMBER() 回退分页 —— 那需要把整条查询再包一层派生表、"
                + "并伪造一个排序列，与「尽量不产生非人类直觉的 SQL」的目标冲突。"
                + "出路：① 升级到要求的版本；② 若必须留在旧版，用 Ado/Db 逃生舱手写该库的分页语句。"
                + "（这条检查只在连接打开时执行一次；ToRendered() 不连库，不受影响。）",
                Feature,
                dialectName,
                null);
        }

        /// <summary>
        /// 把驱动的版本串解析成可比较的 <see cref="Version"/>；解析不出返回 false。
        /// <para>
        /// 只取前三段就够做「大版本门槛」判断：第四段（SQL Server 的 build）不影响语法能力。
        /// 段数不足或含非数字时按失败处理（不猜）。
        /// </para>
        /// </summary>
        private static bool TryParse(string raw, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            // ★ B56 / D328：<b>不能直接 <c>new Version(raw)</c></b>。
            //   真实驱动的 ServerVersion 常带后缀，而 `Version` 一律解析失败：
            //     MySqlConnector  "8.0.32-0ubuntu0.22.04.1" / "5.7.42-log"
            //     Npgsql          "16.2 (Debian 16.2-1.pgdg120+1)"
            //   而解析失败在 <see cref="Require"/> 里是**放行**（刻意防误杀）⇒
            //   容器化 / Debian / Alpine 部署上这条门禁**等于不存在**。
            //   修法：先截掉第一个分隔符（`-` / 空格 / `(` / `+`）之后的部分，
            //   再逐段只取<b>前导数字</b>，最后统一补齐三段。
            string s = raw.Trim();

            int cut = s.IndexOfAny(new char[] { '-', ' ', '(', '+' });
            if (cut > 0)
            {
                s = s.Substring(0, cut);
            }

            string[] parts = s.Split('.');
            int[] nums = new int[3];
            int count = 0;

            for (int i = 0; i < parts.Length && count < 3; i++)
            {
                string part = parts[i];
                int end = 0;
                while (end < part.Length && part[end] >= '0' && part[end] <= '9')
                {
                    end++;
                }

                // 段首不是数字 ⇒ 不猜（与类注释「不猜」一致）。
                if (end == 0)
                {
                    return false;
                }

                int value;
                if (!int.TryParse(part.Substring(0, end), out value))
                {
                    return false;
                }

                nums[count] = value;
                count++;
            }

            if (count == 0)
            {
                return false;
            }

            // ★ 统一补齐三段：`new Version(8, 0)` 的 Revision 是 -1，
            //   与 `new Version(8, 0, 0)` 做 >= 比较结果不同（B56 的坑）。
            version = new Version(nums[0], nums[1], nums[2]);

            // ★ <b>全 0 视为「未知」而非「版本 0」</b>：没有任何真实服务器会报 0.0.0，
            //   而测试替身 / 未握手的连接常给出 "0"。若当成真版本，就会抛
            //   「服务端版本过低：要求 11.0，实际 0」—— 那是**误杀**，不是检查。
            //   与类注释口径一致：解析不出就放行（宁可漏检，不可误杀）。
            if (nums[0] == 0 && nums[1] == 0 && nums[2] == 0)
            {
                version = null;
                return false;
            }

            return true;
        }
    }
}
