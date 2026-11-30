# 生成 src/BobIme.Core/CommonChars.cs：GB2312 一、二级汉字集（6763 字）。
# 用法：python tools/gen_common_chars.py（在仓库根下运行）。
import io


def gb2312_hanzi():
    out = []
    for hi in range(0xB0, 0xF8):
        for lo in range(0xA1, 0xFF):
            try:
                s = bytes([hi, lo]).decode('gb2312')
            except UnicodeDecodeError:
                continue
            if len(s) == 1 and '\u4e00' <= s <= '\u9fff':
                out.append(s)
    return ''.join(out)


chars = gb2312_hanzi()
assert len(chars) == 6763, len(chars)

lines = []
per = 100
for i in range(0, len(chars), per):
    chunk = chars[i:i + per]
    suffix = ' +' if i + per < len(chars) else ';'
    lines.append('        "%s"%s' % (chunk, suffix))

body = '\r\n'.join(lines)
text = (
    'namespace BobIme.Core;\r\n'
    '\r\n'
    '/// <summary>\r\n'
    '/// GB2312 一、二级汉字集（6763 个）。不在这个集合里的单字按生僻字处理，排在词组之后。\r\n'
    '/// 数据由 GB2312 汉字区（0xB0A1–0xF7FE）逐码位解码生成，不随词库文件变动。\r\n'
    '/// </summary>\r\n'
    'public static class CommonChars\r\n'
    '{\r\n'
    '    private static readonly HashSet<char> Set = [.. Chars];\r\n'
    '\r\n'
    '    public static bool Contains(char c) => Set.Contains(c);\r\n'
    '\r\n'
    '    private const string Chars =\r\n'
    + body + '\r\n'
    '}\r\n'
)
with io.open('src/BobIme.Core/CommonChars.cs', 'w', encoding='utf-8', newline='') as f:
    f.write(text)
print('written', len(chars), 'chars')
