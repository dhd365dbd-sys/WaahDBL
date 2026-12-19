using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace WaahDBL
{
    /// <summary>
    /// <b>进程级的临时表名登记册</b>：负责两件事 —— 生成不重名的自动名、记录「本进程里还活着」的表名。
    /// <para>
    /// <b>为什么需要它</b>（两件事各自的理由）：
    /// <list type="number">
    /// <item><b>自动命名必须不重名</b>。<c>db.TempTable&lt;T&gt;()</c> 不给名字时，若用「随机 8 位」
    /// 生成，多线程并发创建就变成概率问题（生日碰撞）：并发 1 万个表时撞名概率已不可忽略。
    /// 一旦撞名，两个线程会操作同一张表 —— 然后其中一个 <c>Drop</c> 掉它，另一个凭空失败。
    /// 这里改成<b>进程内自增序号</b>：<c>Interlocked.Increment</c> 是原子的，<b>序号</b>不可能重复。
    /// ⚠️ <b>但「序号不重复」不等于「名字不重复」</b>（D259 的教训）：名字还要经过
    /// <see cref="Alphabet"/> 的 36 进制编码，<b>编码表本身必须是单射</b>。
    /// 早先它被打成 <c>"0123456789…"</c>（前 10 位重复了 9 与 8），于是第 6 张表左右就撞名 ——
    /// 序号明明不同，名字却落到同一个字符上。本段原来写的是「重名不可能发生」，
    /// 那句话在编码表错误时是<b>假的</b>，而且它让人以为不必再验证。
    /// 序号用 36 进制编码，名字短（<c>tmp_1</c> … <c>tmp_zzzzzz</c>），
    /// 免得顶到 Oracle 的 30 字节旧限制（映射后是 <c>TMP_ + 名 + _ + 8 位随机</c>）。
    /// </item>
    /// <item><b>残留清理不能误杀自己的表</b>。<c>DropOrphanTempTables</c> 会扫库里的
    /// <c>TMP_*</c> 并删掉它们；本进程里<b>还活着</b>（甚至正在用）的表必须先排除掉 ——
    /// 数据库只能挡住「有数据的 Oracle GTT」（<c>ORA-14452</c>），空表挡不住。
    /// 登记册让「自己的表」无论如何都不会被自己人清掉。
    /// </item>
    /// </list>
    /// </para>
    /// <para>
    /// 跨进程同名不会冲突：四家的临时表是<b>会话级</b>的；Oracle 的映射名带 8 位随机后缀。
    /// 所以这里只保证<b>进程内</b>唯一，不需要全局唯一。
    /// </para>
    /// </summary>
    internal static class TempTableTracker
    {
        /// <summary>
        /// base36 的字符表。<b>必须恰好是 0-9a-z 各一次</b>（D259）——
        /// 即<b>十位按 0 到 9 顺序、后接 a 到 z 顺序</b>。<b>不要</b>把历史 bug 的那串和它并列写在这里：
        /// 两串 36 字符只差前 10 位，肉眼几乎分不出（这段注释本身就曾因此写反过）。
        /// <para>
        /// 历史上的错误版本 —— 前 10 位打成
        /// <c>0,3,4,1,9,8,9,7,8,9</c>：<b>重复了 9 与 8、缺了 2 与 5 与 6</b>。
        /// 于是「序号 → 名字」不是单射：不同序号会落到同一个字符上，
        /// 而 <see cref="NextAutoName"/> 的注释还写着「不可能两次拿到同一个值」——
        /// 实际第 6 张临时表左右就会与前面的名字撞上（撞名后是清错表，比报错更难查）。
        /// </para>
        /// </summary>
        private const string Alphabet = "0123456789abcdefghijklmnopqrstuvwxyz";

        /// <summary>
        /// <b>编码表单射自检</b>（D259 的教训固化）。
        /// <para>
        /// 这张表曾被写成 <c>"0123456789…"</c>（重复 9 与 8、缺 2/5/6），
        /// 于是"序号不重复"被编码成了"名字重复"，撞名后是<b>清错表</b>——
        /// 比报错更难查，而且当初的注释还写着"重名不可能"（那句话本身害人）。
        /// 静态构造里校验一次：长度必须是 36 且 36 个字符互不相同。
        /// 成本是一次 36 字符的扫描，换掉"下一个人改错表却没人发现"。
        /// </para>
        /// </summary>
        static TempTableTracker()
        {
            if (Alphabet.Length != 36)
            {
                throw new InvalidOperationException(
                    "TempTableTracker.Alphabet 长度必须是 36（0-9 + a-z），实际 " + Alphabet.Length + "。");
            }

            HashSet<char> seen = new HashSet<char>();

            for (int i = 0; i < Alphabet.Length; i++)
            {
                if (!seen.Add(Alphabet[i]))
                {
                    throw new InvalidOperationException(
                        "TempTableTracker.Alphabet 不是单射：字符 '" + Alphabet[i]
                        + "' 重复出现（位置 " + i + "）。编码表必须恰好是 0-9a-z 各一次 ——"
                        + "否则不同序号会编码出同一个名字，并发建表撞名后是清错表（D259）。");
                }
            }
        }

        private static long _sequence;

        /// <remarks>
        /// ★ <b>用 <c>OrdinalIgnoreCase</c> 而不是 <c>Ordinal</c></b>（D245）：这张字典的用途就是
        /// 「这个名字是不是我自己的」，而判断语义<b>本来就是忽略大小写</b>
        /// （Oracle 的元数据一律大写、SQL Server 的 <c>#t</c> 保持原样）。
        /// 此前的写法是「字典按序数存 + <c>ContainsKey</c> 按序数查 + 查不到再<b>线性扫一遍</b>
        /// 用 <c>OrdinalIgnoreCase</c> 比」—— 同一个语义有两套实现，代价是 <b>O(n) 全表扫</b>，
        /// 而且 <c>TMP_1</c> 与 <c>tmp_1</c> 会在字典里存成<b>两份</b>。
        /// 让字典自己承担这个语义，一次 <c>ContainsKey</c> 就够。
        /// </remarks>
        private static readonly ConcurrentDictionary<string, byte> Live =
            new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 生成一个<b>进程内绝不重名</b>的自动逻辑名（形如 <c>tmp_1</c> / <c>tmp_1f</c>）。
        /// <para>线程安全：原子自增，不需要锁，也不可能两次拿到同一个值。</para>
        /// </summary>
        internal static string NextAutoName()
        {
            long value = Interlocked.Increment(ref _sequence);
            return "tmp_" + ToBase36(value);
        }

        /// <summary>登记「这张表在本进程里活着」（建表成功后调用）。</summary>
        /// <param name="mappedName">方言映射后的真实名（含 <c>#</c> 前缀等）。</param>
        internal static void MarkAlive(string mappedName)
        {
            if (!string.IsNullOrEmpty(mappedName))
            {
                Live[mappedName] = 0;
            }
        }

        /// <summary>注销（删除成功后调用）。</summary>
        /// <param name="mappedName">方言映射后的真实名。</param>
        internal static void MarkDropped(string mappedName)
        {
            if (!string.IsNullOrEmpty(mappedName))
            {
                byte ignored;
                Live.TryRemove(mappedName, out ignored);
            }
        }

        /// <summary>这张表是不是本进程里活着的（残留清理据此跳过自己人）。</summary>
        /// <param name="mappedName">方言映射后的真实名（比较忽略大小写，由字典的比较器承担）。</param>
        internal static bool IsAlive(string mappedName)
        {
            if (string.IsNullOrEmpty(mappedName))
            {
                return false;
            }

            // 字典本身用 OrdinalIgnoreCase 构造，一次查找即可 ——
            // 此前「序数查一次 + 忽略大小写线性扫一遍」的双实现已合并（D245）。
            return Live.ContainsKey(mappedName);
        }

        /// <summary>36 进制编码（小写）：比十进制短，且只用标识符合法字符。</summary>
        private static string ToBase36(long value)
        {
            if (value <= 0)
            {
                return "0";
            }

            char[] buffer = new char[13];   // long.MaxValue 的 36 进制是 13 位
            int index = buffer.Length;
            while (value > 0)
            {
                buffer[--index] = Alphabet[(int)(value % 36)];
                value /= 36;
            }

            return new string(buffer, index, buffer.Length - index);
        }
    }
}
