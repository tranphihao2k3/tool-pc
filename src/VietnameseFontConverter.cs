using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace LapDoctor
{
    public static class VietnameseFontConverter
    {
        // Complete standard 134 Vietnamese character table (Unicode NFC)
        private static readonly string[] UniChars = new[]
        {
            "à","á","ả","ã","ạ","ă","ằ","ắ","ẳ","ẵ","ặ","â","ầ","ấ","ẩ","ẫ","ậ",
            "đ",
            "è","é","ẻ","ẽ","ẹ","ê","ề","ế","ể","ễ","ệ",
            "ì","í","ỉ","ĩ","ị",
            "ò","ó","ỏ","õ","ọ","ô","ồ","ố","ổ","ỗ","ộ","ơ","ờ","ớ","ở","ỡ","ợ",
            "ù","ú","ủ","ũ","ụ","ư","ừ","ứ","ử","ữ","ự",
            "ỳ","ý","ỷ","ỹ","ỵ",
            "À","Á","Ả","Ã","Ạ","Ă","Ằ","Ắ","Ẳ","Ẵ","Ặ","Â","Ầ","Ấ","Ẩ","Ẫ","Ậ",
            "Đ",
            "È","É","Ẻ","Ẽ","Ẹ","Ê","Ề","Ế","Ể","Ễ","Ệ",
            "Ì","Í","Ỉ","Ĩ","Ị",
            "Ò","Ó","Ỏ","Õ","Ọ","Ô","Ồ","Ố","Ổ","Ỗ","Ộ","Ơ","Ờ","Ớ","Ở","Ỡ","Ợ",
            "Ù","Ú","Ủ","Ũ","Ụ","Ư","Ừ","Ứ","Ử","Ữ","Ự",
            "Ỳ","Ý","Ỷ","Ỹ","Ỵ"
        };

        // TCVN3 (ABC / .VnTime) mapping (Windows-1252 codepoints)
        private static readonly string[] Tcvn3Chars = new[]
        {
            "µ","¸","¶","·","¹","¨","»","¾","¼","½","Æ","©","Ç","Ê","È","É","Ë",
            "®",
            "Ì","Ð","Î","Ï","Ñ","ª","Ò","Õ","Ó","Ô","Ö",
            "×","Ý","Ø","Ü","Þ",
            "ß","ã","á","â","ä","«","å","è","æ","ç","é","¬","ê","í","ë","ì","î",
            "ï","ó","ñ","ò","ô","­","õ","ø","ö","÷","ù",
            "ú","ý","û","ü","þ",
            "µ","¸","¶","·","¹","¡","»","¾","¼","½","Æ","¢","Ç","Ê","È","É","Ë",
            "§",
            "Ì","Ð","Î","Ï","Ñ","£","Ò","Õ","Ó","Ô","Ö",
            "×","Ý","Ø","Ü","Þ",
            "ß","ã","á","â","ä","¤","å","è","æ","ç","é","¥","ê","í","ë","ì","î",
            "ï","ó","ñ","ò","ô","¦","õ","ø","ö","÷","ù",
            "ú","ý","û","ü","þ"
        };

        // VNI-Windows (VNI-Times) mapping (1-char and 2-char sequences)
        private static readonly string[] VniChars = new[]
        {
            "aø","aù","aû","aõ","aï","aê","aè","aé","aú","aü","aë","aâ","aà","aá","aå","aã","aä",
            "ñ",
            "eø","eù","eû","eõ","eï","eâ","eà","eá","eå","eã","eä",
            "ì","í","æ","ó","ò",
            "oø","où","oû","oõ","oï","oâ","oà","oá","oå","oã","oä","ô","ôø","ôù","ôû","ôõ","ôï",
            "uø","uù","uû","uõ","uï","ö","öø","öù","öû","öõ","öï",
            "yø","yù","yû","yõ","î",
            "AØ","AÙ","AÛ","AÕ","AÏ","AÊ","AÈ","AÉ","AÚ","AÜ","AË","AÂ","AÀ","AÁ","AÅ","AÃ","AÄ",
            "Ñ",
            "EØ","EÙ","EÛ","EÕ","EÏ","EÂ","EÀ","EÁ","EÅ","EÃ","EÄ",
            "Ì","Í","Æ","Ó","Ò",
            "OØ","OÙ","OÛ","OÕ","OÏ","OÂ","OÀ","OÁ","OÅ","OÃ","OÄ","Ô","ÔØ","ÔÙ","ÔÛ","ÔÕ","ÔÏ",
            "UØ","UÙ","UÛ","UÕ","UÏ","Ö","ÖØ","ÖÙ","ÖÛ","ÖÕ","ÖÏ",
            "YØ","YÙ","YÛ","YÕ","Î"
        };

        private static readonly Dictionary<string, string> _uniToTcvn3 = new Dictionary<string, string>();
        private static readonly Dictionary<string, string> _uniToVni = new Dictionary<string, string>();
        private static readonly Dictionary<char, string> _tcvn3ToUni = new Dictionary<char, string>();
        private static readonly List<KeyValuePair<string, string>> _vniToUniSorted = new List<KeyValuePair<string, string>>();

        static VietnameseFontConverter()
        {
            for (int i = 0; i < UniChars.Length; i++)
            {
                _uniToTcvn3[UniChars[i]] = Tcvn3Chars[i];
                _uniToVni[UniChars[i]] = VniChars[i];

                // For TCVN3 -> Unicode, keep first occurrence (lowercase for shared slots; uppercase for ¡¢£¤¥¦§)
                char tc = Tcvn3Chars[i][0];
                if (!_tcvn3ToUni.ContainsKey(tc))
                    _tcvn3ToUni[tc] = UniChars[i];
            }

            var vniMap = new Dictionary<string, string>();
            for (int i = 0; i < UniChars.Length; i++)
            {
                if (!vniMap.ContainsKey(VniChars[i]))
                    vniMap[VniChars[i]] = UniChars[i];
            }
            // Longest sequences first (2-char VNI before 1-char VNI!)
            _vniToUniSorted = vniMap.OrderByDescending(kv => kv.Key.Length).ToList();
        }

        public static string DetectEncoding(string text)
        {
            if (string.IsNullOrEmpty(text)) return "unicode";
            int uniHits = 0, tcvnHits = 0, vniHits = 0;

            foreach (char ch in text)
            {
                if ((ch >= '\u0102' && ch <= '\u01B0') || (ch >= '\u1EA0' && ch <= '\u1EF9'))
                    uniHits += 4;
                else if ("µ¸¶·¹¨»¾¼½Æ©ÇÊÈÉË®ÐÑªÕÖ×Þßãä«åæçé¬íîïóôõøö÷ùúûüþ¡¢£¤¥¦§".IndexOf(ch) >= 0)
                    tcvnHits++;
            }

            // VNI uniquely uses ASCII vowel + diacritic byte pairs (never seen in TCVN3)
            for (int i = 0; i + 1 < text.Length; i++)
            {
                char a = text[i], b = text[i + 1];
                if ("aAeEoOuUyY".IndexOf(a) >= 0 && "øùûõïâàáåãäêèéúüëØÙÛÕÏÂÀÁÅÃÄÊÈÉÚÜË".IndexOf(b) >= 0)
                    vniHits += 5;
                else if ((a == 'ô' || a == 'Ô' || a == 'ö' || a == 'Ö') && "øùûõïØÙÛÕÏ".IndexOf(b) >= 0)
                    vniHits += 5;
            }
            if (text.IndexOf('ñ') >= 0 || text.IndexOf('Ñ') >= 0) vniHits += 3;

            if (uniHits >= tcvnHits && uniHits >= vniHits && uniHits > 0) return "unicode";
            if (vniHits > tcvnHits && vniHits >= 3) return "vni";
            if (tcvnHits >= 2) return "tcvn3";
            return "unicode";
        }

        public static string ConvertText(string text, string fromEnc, string toEnc)
        {
            if (string.IsNullOrEmpty(text)) return "";
            fromEnc = (fromEnc ?? "auto").ToLowerInvariant();
            toEnc = (toEnc ?? "unicode").ToLowerInvariant();

            if (fromEnc == "auto") fromEnc = DetectEncoding(text);
            if (fromEnc == toEnc) return text;

            // Step 1: Normalize to Unicode NFC
            string uni;
            if (fromEnc == "unicode")
            {
                uni = text.Normalize(NormalizationForm.FormC);
            }
            else if (fromEnc == "tcvn3")
            {
                var sb = new StringBuilder(text.Length);
                foreach (char ch in text)
                {
                    string rep;
                    if (_tcvn3ToUni.TryGetValue(ch, out rep)) sb.Append(rep);
                    else sb.Append(ch);
                }
                uni = sb.ToString();
            }
            else if (fromEnc == "vni")
            {
                var sb = new StringBuilder(text.Length);
                int idx = 0;
                while (idx < text.Length)
                {
                    bool matched = false;
                    if (idx + 1 < text.Length)
                    {
                        string pair = text.Substring(idx, 2);
                        for (int k = 0; k < _vniToUniSorted.Count; k++)
                        {
                            var kv = _vniToUniSorted[k];
                            if (kv.Key.Length == 2 && kv.Key == pair)
                            {
                                sb.Append(kv.Value);
                                idx += 2;
                                matched = true;
                                break;
                            }
                        }
                    }
                    if (!matched)
                    {
                        string single = text.Substring(idx, 1);
                        for (int k = 0; k < _vniToUniSorted.Count; k++)
                        {
                            var kv = _vniToUniSorted[k];
                            if (kv.Key.Length == 1 && kv.Key == single)
                            {
                                sb.Append(kv.Value);
                                matched = true;
                                break;
                            }
                        }
                        if (!matched) sb.Append(text[idx]);
                        idx++;
                    }
                }
                uni = sb.ToString();
            }
            else
            {
                uni = text;
            }

            if (toEnc == "unicode") return uni;

            // Step 2: Convert Unicode -> target encoding
            var map = toEnc == "tcvn3" ? _uniToTcvn3 : _uniToVni;
            var outSb = new StringBuilder(uni.Length + 32);
            foreach (char ch in uni)
            {
                string key = ch.ToString();
                string rep;
                if (map.TryGetValue(key, out rep)) outSb.Append(rep);
                else outSb.Append(ch);
            }
            return outSb.ToString();
        }

        public static string ConvertDocxFile(string inputPath, string fromEnc, string toEnc, out int convertedRuns)
        {
            convertedRuns = 0;
            if (!File.Exists(inputPath))
                throw new FileNotFoundException("Không tìm thấy file .docx: " + inputPath);

            string dir = Path.GetDirectoryName(inputPath) ?? "";
            string baseName = Path.GetFileNameWithoutExtension(inputPath);
            string suffix = toEnc == "unicode" ? "_Unicode" : (toEnc == "tcvn3" ? "_TCVN3" : "_VNI");
            string outPath = Path.Combine(dir, baseName + suffix + ".docx");
            File.Copy(inputPath, outPath, true);

            string targetFont = toEnc == "unicode" ? "Times New Roman" : (toEnc == "tcvn3" ? ".VnTime" : "VNI-Times");

            using (var zip = ZipFile.Open(outPath, ZipArchiveMode.Update))
            {
                var xmlEntries = zip.Entries.Where(e =>
                    e.FullName.StartsWith("word/", StringComparison.OrdinalIgnoreCase) &&
                    e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) &&
                    (e.FullName.IndexOf("document", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     e.FullName.IndexOf("header", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     e.FullName.IndexOf("footer", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     e.FullName.IndexOf("footnote", StringComparison.OrdinalIgnoreCase) >= 0)).ToList();

                foreach (var entry in xmlEntries)
                {
                    string xmlText;
                    using (var sr = new StreamReader(entry.Open(), Encoding.UTF8))
                        xmlText = sr.ReadToEnd();

                    var doc = new XmlDocument { PreserveWhitespace = true };
                    doc.LoadXml(xmlText);
                    var nsm = new XmlNamespaceManager(doc.NameTable);
                    nsm.AddNamespace("w", "http://schemas.openxmlformats.org/wordprocessingml/2006/main");

                    var textNodes = doc.SelectNodes("//w:t", nsm);
                    if (textNodes != null)
                    {
                        foreach (XmlNode tn in textNodes)
                        {
                            string orig = tn.InnerText;
                            if (string.IsNullOrEmpty(orig)) continue;
                            string conv = ConvertText(orig, fromEnc, toEnc);
                            if (conv != orig)
                            {
                                tn.InnerText = conv;
                                convertedRuns++;
                            }
                        }
                    }

                    // Update legacy font attributes (.Vn*, VNI-*) to targetFont
                    var fontNodes = doc.SelectNodes("//w:rFonts", nsm);
                    if (fontNodes != null)
                    {
                        foreach (XmlNode fn in fontNodes)
                        {
                            if (fn.Attributes == null) continue;
                            foreach (XmlAttribute attr in fn.Attributes)
                            {
                                string v = attr.Value ?? "";
                                if (v.StartsWith(".Vn", StringComparison.OrdinalIgnoreCase) || v.StartsWith("VNI-", StringComparison.OrdinalIgnoreCase) || v.StartsWith("VNI ", StringComparison.OrdinalIgnoreCase))
                                {
                                    attr.Value = targetFont;
                                }
                            }
                        }
                    }

                    using (var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                    {
                        sw.BaseStream.SetLength(0);
                        doc.Save(sw);
                    }
                }
            }

            return outPath;
        }
    }
}
