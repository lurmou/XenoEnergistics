using System;
using System.Collections.Generic;
using System.Globalization;
using Barotrauma;

namespace XenoEnergistics.Core
{
    /// <summary>
    /// AE2 RepoSearch-inspired item query matcher supporting OR ('|'), space-delimited AND terms,
    /// '#tag', '$description', and '*identifier' prefixes. Pure C# with zero client GUI types.
    /// </summary>
    public static class XeSearchMatcher
    {
        public static bool Matches(
            string? query,
            string? displayName,
            string? identifier,
            string? description = null,
            IEnumerable<Identifier>? tags = null)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return true;
            }

            string trimmed = query.Trim();
            string[] orBranches = trimmed.Split('|');
            bool hasNonEmptyBranch = false;

            for (int b = 0; b < orBranches.Length; b++)
            {
                string branch = orBranches[b].Trim();
                if (branch.Length == 0)
                {
                    continue;
                }

                hasNonEmptyBranch = true;
                if (MatchesAndBranch(branch, displayName ?? string.Empty, identifier ?? string.Empty, description ?? string.Empty, tags))
                {
                    return true;
                }
            }

            return !hasNonEmptyBranch;
        }

        private static bool MatchesAndBranch(
            string branch,
            string displayName,
            string identifier,
            string description,
            IEnumerable<Identifier>? tags)
        {
            string[] terms = branch.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            for (int t = 0; t < terms.Length; t++)
            {
                string term = terms[t];
                if (!MatchesSingleTerm(term, displayName, identifier, description, tags))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool MatchesSingleTerm(
            string term,
            string displayName,
            string identifier,
            string description,
            IEnumerable<Identifier>? tags)
        {
            if (term.Length == 0) { return true; }

            char prefix = term[0];
            if (prefix == '#')
            {
                string sub = term.Substring(1);
                if (sub.Length == 0) { return true; }
                if (tags == null) { return false; }
                foreach (var tag in tags)
                {
                    if (!tag.IsEmpty && tag.Value.Contains(sub, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                return false;
            }

            if (prefix == '$')
            {
                string sub = term.Substring(1);
                if (sub.Length == 0) { return true; }
                return description.Contains(sub, StringComparison.OrdinalIgnoreCase);
            }

            if (prefix == '*')
            {
                string sub = term.Substring(1);
                if (sub.Length == 0) { return true; }
                return identifier.Contains(sub, StringComparison.OrdinalIgnoreCase);
            }

            return displayName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                   identifier.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                   XePinyinHelper.MatchesInitials(displayName, term);
        }
    }

    /// <summary>
    /// Zero-dependency Simplified Chinese Pinyin initials helper for quick item search
    /// (e.g. "yxdc" -> "异星电池", "rlb" -> "燃料棒"). Pure managed lookup with no codepage encodings.
    /// </summary>
    public static class XePinyinHelper
    {
        private static readonly Dictionary<char, char> CharToInitial = BuildInitialMap();

        private static Dictionary<char, char> BuildInitialMap()
        {
            var map = new Dictionary<char, char>(512);
            static void Reg(Dictionary<char, char> m, char initial, string chars)
            {
                for (int i = 0; i < chars.Length; i++)
                {
                    m.TryAdd(chars[i], initial);
                }
            }

            Reg(map, 'a', "阿啊艾哀爱安按暗奥澳");
            Reg(map, 'b', "棒板半包宝爆本比闭避边变标表冰兵并玻波播补步部绷铂匕痹备泵钚把白百般搬伴帮保报杯悲北倍被背奔鼻笔必臂边便编扁辨辩兵病拨剥伯博搏薄卜");
            Reg(map, 'c', "舱仓层插查拆产长常场超车彻沉陈称成承城程吃持池充冲虫抽仇出初除楚储处触穿传船串创吹春纯词此刺从粗促催翠存村错醇");
            Reg(map, 'd', "大代带待单但弹当挡刀导倒到道得灯等低滴敌底地第电垫店淀调掉跌丁定东冬动冻斗豆毒独读堵肚端短段断对队盾多夺朵堆惰");
            Reg(map, 'e', "恶额俄厄扼恩尔耳二");
            Reg(map, 'f', "发乏伐罚法帆番翻凡烦反返范犯方防房放飞非啡肥肺废费分纷粉份奋丰风封疯峰锋蜂逢缝佛否夫敷服浮福符幅腐辅附复副负富赋");
            Reg(map, 'g', "改概钙盖干甘杆感刚钢缸高膏搞稿告割歌格隔个各给根跟更工弓公功攻供共构购够估孤古骨谷股固故顾瓜刮挂关观官管惯贯光广归规硅轨鬼柜滚锅果过");
            Reg(map, 'h', "海害含寒函韩汉汗焊旱行航豪好号耗喝合盒和河核荷黑很狠恨恒横衡轰红宏洪虹候后呼乎忽胡护互花华滑化划画话坏欢还环换患荒黄皇灰恢挥辉回毁汇会绘混活火伙或货获");
            Reg(map, 'j', "击机基积奇迹极急疾即集级计记技际济继寄加夹佳家甲钾价架假驾尖坚间肩兼监简减检剪见建健舰剑渐将浆奖讲交胶焦角脚叫较接阶皆节劫杰洁结解姐戒界借巾今金斤紧锦进近尽劲禁经精晶京惊井警净静镜纠久九酒旧就救居局矩举巨具拒剧距聚卷绝决掘军均君");
            Reg(map, 'k', "开刊看康抗考烤靠科颗壳可克刻客肯空孔控口扣枯苦库裤酷夸跨块快宽款狂况矿框亏奎馈困扩括阔");
            Reg(map, 'l', "拉啦蓝栏拦篮兰览懒烂滥郎狼朗浪劳牢老酪乐雷累冷厘离梨犁理力历立丽利励例粒连联怜帘莲炼练链凉良粮两亮谅辆辽聊了料裂烈劣林临邻磷灵凌零龄铃领另令流留榴硫柳六龙笼隆垄楼漏卢炉颅卤鲁陆录路露旅铝绿氯率滤卵乱略轮伦论罗螺逻络落");
            Reg(map, 'm', "麻马吗码买卖迈麦脉满慢漫忙芒盲猫毛矛茅茂冒帽貌没枚煤眉美镁每妹门闷们萌盟猛梦迷谜米密秘眠免棉勉面苗描瞄秒灭民敏名明鸣命摸模膜摩磨魔抹末沫莫漠墨母木目幕牧墓暮");
            Reg(map, 'n', "拿哪那纳钠乃奶耐男南难囊挠脑闹内嫩能尼泥拟逆年念娘酿鸟尿捏您宁凝牛扭纽农浓弄奴努怒女暖挪诺");
            Reg(map, 'o', "欧偶");
            Reg(map, 'p', "爬怕拍排牌派盘判叛盼旁胖抛炮泡跑配佩喷盆朋棚蓬膨碰批披皮疲脾匹辟偏片篇骗漂飘票拼贫频品平评凭瓶坡泼颇破剖扑铺朴普谱");
            Reg(map, 'q', "七期欺漆齐其奇歧祈骑棋旗企启起气器弃汽契千迁牵铅谦签前潜浅欠枪腔强墙抢悄敲乔桥瞧巧切且窃亲侵秦青清轻倾情晴请庆穷丘秋球求区驱曲屈趋躯取去圈全权泉拳劝缺却确雀裙群");
            Reg(map, 'r', "燃染让饶扰绕热人仁忍认任扔仍日荣容溶熔融柔肉如儒乳入软锐瑞润若弱");
            Reg(map, 's', "撒洒塞赛三散桑丧扫色森杀沙纱刹砂傻啥晒山删衫闪伤商上尚烧少哨稍绍奢射涉设社摄申伸身深神审肾甚渗慎升生声牲胜绳省圣盛剩尸失师诗施狮湿十石时识实拾食史使始士氏世市式示事侍势视试室适饰释收手守首寿受兽售瘦书抒枢殊输叔舒熟暑署属鼠术束述树竖数刷衰摔甩帅双谁水税睡顺瞬说丝司私思斯死四寺似饲松送颂搜艘苏俗素速塑酸算虽随髓碎损笋缩所锁索");
            Reg(map, 't', "他她它踏台太态泰钛钍贪摊滩瘫谈坛痰炭碳探汤堂糖躺趟掏涛逃桃陶淘讨套特腾藤梯踢提题体替天添田甜填挑条跳贴铁厅听停庭挺通同铜童统痛偷头投透突图徒涂途屠土吐兔团推腿退吞托拖脱妥拓");
            Reg(map, 'w', "挖哇瓦歪外弯湾丸完玩顽挽晚碗万王亡网往忘望危威微为围违唯维伟伪尾纬未位味胃喂慰温文纹闻稳问翁窝我沃卧握乌污屋无钨五午舞伍武物务误雾");
            Reg(map, 'x', "西吸希息稀悉膝习席袭洗喜系细隙瞎狭霞下吓夏先仙鲜纤咸贤弦嫌显险现献县线限相香箱详响想向象项像削消宵硝销小晓笑效些协邪胁挟携斜谐写泄泻卸屑械谢霰心辛欣新薪信兴星腥刑行形型醒兴幸性凶兄胸雄熊修休羞朽秀绣袖锈须虚需许序叙蓄绪续宣玄旋选学雪血勋寻巡询讯训迅");
            Reg(map, 'y', "压呀押鸦鸭牙芽崖哑雅亚咽烟淹延严言岩炎沿研盐颜掩眼演厌宴艳验焰雁燕央扬羊阳杨洋仰养氧样腰邀窑谣摇遥咬药要耀爷也冶野业叶页夜液一衣医依仪宜移遗疑乙已以蚁倚椅义亿忆艺议亦异役译易疫益谊意毅翼因阴音银引饮隐印应英鹰迎营盈影映硬拥永勇涌用优忧悠尤铀由邮游友有又右幼诱于予余鱼娱渔与宇羽雨语玉狱欲域遇御愈预育喻浴寓裕元员园原圆援源远怨院愿约月岳悦阅跃越云匀允陨运晕韵孕");
            Reg(map, 'z', "杂砸灾栽宰载再在咱暂赞脏葬遭糟早枣澡燥躁责择则泽贼怎曾增扎渣炸闸眨诈摘宅窄债沾粘斩展占战站张章掌涨丈仗帐障招找召兆照罩遮折哲者这真珍针侦诊镇阵震争征挣睁整正证症之支汁芝枝知织肢脂植殖执值直职止只旨址纸指至志制治质置中忠终钟衷肿种众重舟州洲周轴昼皱猪珠株诸逐竹烛煮嘱主柱助住注驻祝著筑抓爪专砖转赚桩装庄状撞追准捉桌着仔子自字总纵走租足族阻组祖钻嘴最罪醉尊遵昨左作坐座做");
            return map;
        }

        public static string GetInitials(string? text)
        {
            if (string.IsNullOrEmpty(text)) { return string.Empty; }
            Span<char> buf = text.Length <= 128 ? stackalloc char[text.Length] : new char[text.Length];
            int len = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
                {
                    buf[len++] = ch;
                }
                else if (ch >= 'A' && ch <= 'Z')
                {
                    buf[len++] = (char)(ch + ('a' - 'A'));
                }
                else if (CharToInitial.TryGetValue(ch, out char initial))
                {
                    buf[len++] = initial;
                }
            }
            return len == 0 ? string.Empty : new string(buf.Slice(0, len));
        }

        public static bool MatchesInitials(string? text, string? query)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query)) { return false; }
            string q = query.Trim();
            if (q.Length == 0) { return false; }
            for (int i = 0; i < q.Length; i++)
            {
                char c = q[i];
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')))
                {
                    return false;
                }
            }
            string initials = GetInitials(text);
            if (initials.Length == 0) { return false; }
            return initials.Contains(q.ToLowerInvariant(), StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// AE2 NumberEntryWidget-inspired quantity expression parser and stepper helper:
    /// supports arithmetic expressions (+, -, *, /, parentheses), '=N' target-stock prefix,
    /// and AE2-style '1 + 10 => 10' stepping.
    /// </summary>
    public static class XeQuantityParser
    {
        public static bool TryEvaluate(string? raw, out int evaluatedValue, out bool isTargetEquals)
        {
            evaluatedValue = 0;
            isTargetEquals = false;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            string expr = raw.Trim();
            if (expr.Length > 64)
            {
                return false;
            }

            if (expr[0] == '=')
            {
                isTargetEquals = true;
                expr = expr.Substring(1).Trim();
                if (expr.Length == 0)
                {
                    return false;
                }
            }

            int pos = 0;
            if (!TryParseExpression(expr, ref pos, out double result))
            {
                return false;
            }

            SkipWhitespace(expr, ref pos);
            if (pos != expr.Length)
            {
                return false;
            }

            if (double.IsNaN(result) || double.IsInfinity(result) || result < 0d)
            {
                return false;
            }

            double clamped = Math.Clamp(Math.Round(result, MidpointRounding.AwayFromZero), 0d, 999999d);
            evaluatedValue = (int)clamped;
            return true;
        }

        public static int ResolveOrderQuantity(
            int evaluatedValue,
            bool isTargetEquals,
            int currentUsableStock,
            int stepUnit,
            int minQty,
            int maxQty)
        {
            int unit = Math.Max(1, stepUnit);
            int low = Math.Max(0, minQty);
            int high = Math.Max(low, maxQty);

            if (isTargetEquals)
            {
                int deficit = evaluatedValue - Math.Max(0, currentUsableStock);
                if (deficit <= 0)
                {
                    return 0;
                }

                int aligned = unit > 1
                    ? ((deficit + unit - 1) / unit) * unit
                    : deficit;
                return Math.Clamp(aligned, low, high);
            }

            int direct = Math.Clamp(evaluatedValue, low, high);
            if (unit > 1)
            {
                int maxAligned = (high / unit) * unit;
                if (maxAligned < unit) { maxAligned = high; }
                int cycles = (direct + unit - 1) / unit;
                return Math.Clamp(cycles * unit, Math.Min(low, maxAligned), maxAligned);
            }

            return direct;
        }

        public static int ComputeStepAdd(int currentValue, int deltaCycles, int stepUnit)
        {
            int unit = Math.Max(1, stepUnit);
            if (deltaCycles > 1 && currentValue == unit)
            {
                return deltaCycles * unit;
            }
            long next = (long)currentValue + (long)deltaCycles * unit;
            return (int)Math.Clamp(next, 0L, 999999L);
        }

        private static void SkipWhitespace(string s, ref int pos)
        {
            while (pos < s.Length && char.IsWhiteSpace(s[pos]))
            {
                pos++;
            }
        }

        private static bool TryParseExpression(string s, ref int pos, out double value)
        {
            if (!TryParseTerm(s, ref pos, out value))
            {
                return false;
            }

            while (true)
            {
                SkipWhitespace(s, ref pos);
                if (pos >= s.Length) { break; }
                char op = s[pos];
                if (op != '+' && op != '-') { break; }
                pos++;
                if (!TryParseTerm(s, ref pos, out double rhs))
                {
                    return false;
                }
                value = op == '+' ? value + rhs : value - rhs;
            }
            return true;
        }

        private static bool TryParseTerm(string s, ref int pos, out double value)
        {
            if (!TryParseFactor(s, ref pos, out value))
            {
                return false;
            }

            while (true)
            {
                SkipWhitespace(s, ref pos);
                if (pos >= s.Length) { break; }
                char op = s[pos];
                if (op != '*' && op != '/') { break; }
                pos++;
                if (!TryParseFactor(s, ref pos, out double rhs))
                {
                    return false;
                }
                if (op == '/')
                {
                    if (Math.Abs(rhs) < 1e-9)
                    {
                        return false;
                    }
                    value /= rhs;
                }
                else
                {
                    value *= rhs;
                }
            }
            return true;
        }

        private static bool TryParseFactor(string s, ref int pos, out double value)
        {
            value = 0d;
            SkipWhitespace(s, ref pos);
            if (pos >= s.Length) { return false; }

            if (s[pos] == '+')
            {
                pos++;
                return TryParseFactor(s, ref pos, out value);
            }
            if (s[pos] == '-')
            {
                pos++;
                if (!TryParseFactor(s, ref pos, out double inner)) { return false; }
                value = -inner;
                return true;
            }
            if (s[pos] == '(')
            {
                pos++;
                if (!TryParseExpression(s, ref pos, out value)) { return false; }
                SkipWhitespace(s, ref pos);
                if (pos >= s.Length || s[pos] != ')') { return false; }
                pos++;
                return true;
            }

            int start = pos;
            bool sawDigit = false;
            bool sawDot = false;
            while (pos < s.Length)
            {
                char ch = s[pos];
                if (char.IsDigit(ch))
                {
                    sawDigit = true;
                    pos++;
                }
                else if (ch == '.' && !sawDot)
                {
                    sawDot = true;
                    pos++;
                }
                else
                {
                    break;
                }
            }

            if (!sawDigit)
            {
                return false;
            }

            return double.TryParse(
                s.Substring(start, pos - start),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out value);
        }
    }
}
