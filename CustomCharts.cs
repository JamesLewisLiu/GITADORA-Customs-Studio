using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using GfdmAudio;

namespace GfdmChartEditor
{
    static class CustomCharts
    {
        static readonly string[] EventNames = { "bpm", "barinfo", "baron", "baroff", "measure", "beat", "chipstart", "chipend", "unk0c", "startpos", "endpos", "note", "auto" };
        static readonly int[] Modern = { 1, 2, 3, 4, 5, 6, 7, 8, 12, 14, 15, 16, 16 };
        static readonly int[] Classic = { 16, 32, 48, 64, 80, 96, 112, 128, -1, 224, 240, 0, 1 };
        static readonly string[] DrumNames = { "hihat", "snare", "bass", "hightom", "lowtom", "rightcymbal", "leftcymbal", "floortom", "leftpedal" };
        static readonly int[] DrumDtx = { 0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x1a, 0x17, 0x1b };
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        static uint Number(Dictionary<string, object> data, string name, uint fallback = 0)
        {
            object value;
            return data.TryGetValue(name, out value) && value != null ? Convert.ToUInt32(value, Invariant) : fallback;
        }

        internal static Sequence ReadJson(string path)
        {
            var root = CustomPackage.Object(CustomPackage.Json().DeserializeObject(File.ReadAllText(path, Encoding.UTF8)));
            string fileFormat = CustomPackage.StringValue(root, "format", true);
            if (fileFormat != "SQ2" && fileFormat != "SQ3") throw new InvalidDataException("JSON 目前支持 SQ2 和 SQ3 架构。");
            bool modern = fileFormat == "SQ3";
            var blocks = new List<SequenceBlock>();
            foreach (object rawChart in Items(root["charts"]))
            {
                var data = CustomPackage.Object(rawChart);
                var header = CustomPackage.Object(data["header"]);
                int part = checked((int)Number(header, "game_type")), level = checked((int)Number(header, "difficulty"));
                int kind = checked((int)Number(header, "is_metadata"));
                if (part > (modern ? 2 : 3) || level > Byte.MaxValue || kind > 1) throw new InvalidDataException("不支持 JSON 的谱面块属性。");
                bool strings = part != 0 || Number(header, "unk_sys") != 0;
                var events = new List<Event>();
                foreach (object rawEvent in Items(data["beat_data"]))
                {
                    var item = CustomPackage.Object(rawEvent);
                    string name = CustomPackage.StringValue(item, "name", true);
                    int index = Array.IndexOf(EventNames, name);
                    uint tick = Number(item, "timestamp"), beat = Number(item, "beat");
                    string native = CustomPackage.StringValue(item, "_studio_bytes");
                    byte[] bytes = native == null ? null : Convert.FromBase64String(native);
                    if (bytes != null && bytes.Length != (modern ? 64 : 16)) bytes = null;
                    int code = index < 0 ? (int)Number(item, "id", 256) : (modern ? Modern : Classic)[index];
                    if (code < 0 || code > 255) throw new InvalidDataException("事件无法转为 " + fileFormat + " " + name);
                    var e = bytes == null ? Sequence.TimingEvent(modern, tick, beat, code) : new Event(bytes);
                    Sequence.Write(e.Bytes, 0, tick);
                    e.Bytes[modern ? 4 : 5] = (byte)code;
                    if (modern) Sequence.Write(e.Bytes, 16, beat);
                    object raw;
                    var value = item.TryGetValue("data", out raw) ? CustomPackage.Object(raw) : new Dictionary<string, object>();
                    if (index == 0)
                    {
                        double bpm = Convert.ToDouble(value["bpm"], Invariant);
                        if (bpm <= 0 || Double.IsNaN(bpm) || Double.IsInfinity(bpm)) throw new InvalidDataException("JSON 节拍需要正数。");
                        Sequence.Write(e.Bytes, modern ? 52 : 8, checked((uint)Math.Round(60000000.0 / bpm)));
                    }
                    if (index == 1)
                    {
                        uint denominator = Number(value, "denominator", 4);
                        int power = 0;
                        while (power < 30 && (1u << power) < denominator) power++;
                        if (denominator != (1u << power)) throw new InvalidDataException("拍号分母必须是 2 的幂。");
                        e.Bytes[modern ? 52 : 12] = checked((byte)Number(value, "numerator", 4));
                        e.Bytes[modern ? 53 : 13] = (byte)power;
                    }
                    if (modern && (index == 6 || index >= 11)) Sequence.Write(e.Bytes, 20, Number(value, "unk"));
                    if (index >= 11)
                    {
                        string laneName = CustomPackage.StringValue(value, "note") ?? "auto";
                        bool auto = name == "auto" || laneName == "auto" || Number(value, "auto_note") != 0;
                        uint sound = Number(value, "sound_id"), length = Number(value, "note_length"), hold = Number(value, "hold_duration");
                        int lane = ParseLane(laneName, part, modern, (int)Number(value, "_studio_lane", 255));
                        byte volume = checked((byte)Number(value, "volume", 127));
                        int wail = checked((int)Number(value, "guitar_special", Number(value, "wail_misc")));
                        if (modern)
                        {
                            Sequence.Write(e.Bytes, 8, hold);
                            Sequence.Write(e.Bytes, 32, sound);
                            Sequence.Write(e.Bytes, 36, length);
                            e.Bytes[45] = volume;
                            e.Bytes[46] = checked((byte)Number(value, "auto_volume", auto && part == 0 ? 1u : 0));
                            e.Bytes[48] = (byte)lane;
                            e.Bytes[49] = checked((byte)Number(value, "wail_misc"));
                            e.Bytes[50] = checked((byte)wail);
                            e.Bytes[52] = (byte)(auto ? 1 : 0);
                        }
                        else
                        {
                            e.Bytes[5] = (byte)(auto ? 1 : 0);
                            e.Bytes[4] = (byte)((auto ? 0 : lane) | (part != 0 && (wail & 1) != 0 ? 32 : 0));
                            Sequence.WriteShort(e.Bytes, 8, checked((ushort)sound));
                            Sequence.WriteShort(e.Bytes, 10, checked((ushort)length));
                            e.Bytes[12] = volume;
                        }
                    }
                    events.Add(e);
                }
                var block = Sequence.NewBlock(modern, strings, kind, part, level, events.ToArray());
                if (modern)
                {
                    Sequence.WriteShort(block.Prefix, 40, checked((ushort)Number(header, "time_division", 300)));
                    Sequence.WriteShort(block.Prefix, 42, checked((ushort)Number(header, "beat_division", 480)));
                }
                blocks.Add(new SequenceBlock(block.Prefix, block.HeaderOffset, block.Events, block.Suffix, modern));
            }
            var timing = blocks.SingleOrDefault(b => b.Kind == 1);
            if (timing == null) throw new InvalidDataException("JSON 缺少共享节拍。");
            return Sequence.Combine(Number(root, "musicid"), timing, blocks.Where(b => b.Kind == 0).ToArray());
        }

        static IEnumerable<object> Items(object value)
        {
            var list = value as System.Collections.IList;
            if (list == null) throw new InvalidDataException("JSON 需要数组。");
            return list.Cast<object>();
        }

        static string LaneName(SequenceBlock chart, int lane)
        {
            if (!chart.Strings) return lane >= 0 && lane < DrumNames.Length ? DrumNames[lane] : "auto";
            string prefix = chart.Part == 2 ? "b_" : "g_";
            if (chart.IsOpen(lane)) return prefix + "open";
            string keys = chart.Modern ? "rgbyp" : "rgb";
            return prefix + new string(keys.Select((c, i) => (lane & (1 << i)) == 0 ? 'x' : c).ToArray());
        }

        static int ParseLane(string value, int part, bool modern, int fallback)
        {
            if (value == "auto") return fallback;
            if (part == 0)
            {
                int drum = Array.IndexOf(DrumNames, value);
                if (drum < 0 || (!modern && drum > 5)) throw new InvalidDataException("该格式不支持鼓轨 " + value);
                return drum;
            }
            if (value == "g_open" || value == "b_open") return modern ? 0 : 16;
            string keys = modern ? "rgbyp" : "rgb";
            if (value.Length != keys.Length + 2) throw new InvalidDataException("弦乐轨道格式无效 " + value);
            int result = 0;
            for (int i = 0; i < keys.Length; i++)
            {
                if (value[i + 2] == keys[i]) result |= 1 << i;
                else if (value[i + 2] != 'x') throw new InvalidDataException("弦乐轨道格式无效 " + value);
            }
            return result;
        }

        internal static byte[] Json(Sequence sequence)
        {
            return CustomPackage.JsonBytes(new { format = sequence.Modern ? "SQ3" : "SQ2", musicid = sequence.MusicId,
                charts = sequence.Blocks.Where(b => b.Kind <= 1).Select(b => new {
                    header = new { unk_sys = b.Prefix[b.HeaderOffset + 20], is_metadata = b.Kind, difficulty = b.Level,
                        game_type = b.Part, time_division = b.Rate, beat_division = b.BeatDivision },
                    beat_data = b.Events.Select(e =>
                    {
                        int type = b.Type(e);
                        int index = Array.IndexOf(b.Modern ? Modern : Classic, type);
                        var data = new Dictionary<string, object>();
                        if (index == 0) data.Add("bpm", 60000000.0 / Bin.UInt(e.Bytes, b.Modern ? 52 : 8));
                        if (index == 1)
                        {
                            data.Add("numerator", e.Bytes[b.Modern ? 52 : 12]);
                            data.Add("denominator", 1 << e.Bytes[b.Modern ? 53 : 13]);
                        }
                        if (b.Modern && (index == 6 || b.IsNote(e))) data.Add("unk", Bin.UInt(e.Bytes, 20));
                        if (b.IsNote(e))
                        {
                            data.Add("note", b.Auto(e) ? "auto" : LaneName(b, b.Lane(e)));
                            data.Add("_studio_lane", b.Lane(e));
                            data.Add("sound_id", b.Sound(e));
                            data.Add("volume", b.Volume(e));
                            data.Add("note_length", b.Length(e));
                            data.Add("hold_duration", b.Hold(e));
                            data.Add("auto_note", b.Auto(e) ? 1 : 0);
                            data.Add("auto_volume", b.Modern ? e.Bytes[46] : 0);
                            data.Add("wail_misc", b.Modern ? e.Bytes[49] : b.Wail(e) ? 1 : 0);
                            data.Add("guitar_special", b.Modern ? e.Bytes[50] : b.Wail(e) ? 1 : 0);
                        }
                        return new { id = type, name = index < 0 ? "unknown" : EventNames[index], timestamp = e.Tick,
                            timestamp_ms = (double)e.Tick / b.Rate, beat = b.Modern ? Bin.UInt(e.Bytes, 16) : 0, data = data,
                            _studio_bytes = Convert.ToBase64String(e.Bytes) };
                    }).ToArray()
                }).ToArray() });
        }

        internal static Sequence ConvertSequence(Sequence source, bool modern, bool lossy)
        {
            if (source.Modern == modern) return source;
            var originalTiming = source.Blocks.Single(b => b.Kind == 1);
            if (!lossy && source.Blocks.Any(b => b.Kind > 1)) throw new InvalidDataException("源谱含未识别的事件块。可用 --lossy 跳过。");
            var charts = new List<SequenceBlock>();
            SequenceBlock targetTiming = null;
            foreach (var block in source.Blocks.Where(b => b.Kind == 1 || b.Editable))
            {
                var grid = new BeatGrid(source, block);
                var events = new List<Event>();
                int part = block.Part == 3 && modern ? 1 : block.Part;
                foreach (var e in block.Events)
                {
                    int index = Array.IndexOf(block.Modern ? Modern : Classic, block.Type(e));
                    int type = index < 0 ? -1 : (modern ? Modern : Classic)[index];
                    if (type < 0)
                    {
                        if (!lossy) throw new InvalidDataException("目标格式不支持事件 " + block.Type(e) + "。可用 --lossy 跳过。");
                        continue;
                    }
                    uint tick = Scale(e.Tick, block.Rate, 300), beat = block.Modern ? Scale(Bin.UInt(e.Bytes, 16), block.BeatDivision, 480) : grid.Position(e.Tick);
                    var target = Sequence.TimingEvent(modern, tick, beat, type);
                    if (index == 0) Sequence.Write(target.Bytes, modern ? 52 : 8, Bin.UInt(e.Bytes, block.Modern ? 52 : 8));
                    if (index == 1)
                    {
                        target.Bytes[modern ? 52 : 12] = e.Bytes[block.Modern ? 52 : 12];
                        target.Bytes[modern ? 53 : 13] = e.Bytes[block.Modern ? 53 : 13];
                    }
                    if (block.IsNote(e))
                    {
                        int lane = block.Lane(e);
                        uint sound = block.Sound(e), length = Scale(block.Length(e), block.Rate, 300);
                        bool auto = block.Auto(e);
                        if (modern)
                        {
                            target.Bytes[45] = block.Volume(e);
                            target.Bytes[46] = !block.Strings && auto ? (byte)1 : (byte)0;
                            target.Bytes[48] = (byte)(auto && !block.Strings ? 255 : block.IsOpen(lane) ? 0 : lane);
                            target.Bytes[50] = block.Wail(e) ? (byte)1 : (byte)0;
                            target.Bytes[52] = auto ? (byte)1 : (byte)0;
                            Sequence.Write(target.Bytes, 32, sound);
                            Sequence.Write(target.Bytes, 36, length);
                            Sequence.Write(target.Bytes, 20, length == 0 ? (block.Strings ? 0u : 80u) : Math.Max(beat, grid.Position(e.Tick + (double)block.Length(e))) - beat);
                        }
                        else
                        {
                            bool unavailable = (!auto && !block.Strings && lane > 5) || (!auto && block.Strings && lane > 7);
                            if (!lossy && (unavailable || sound > 65535 || length > 65535 || block.Hold(e) != 0 ||
                                (block.Wail(e) && e.Bytes[49] == 2)))
                                throw new InvalidDataException("SQ2 无法保存 " + block.Label + " 的五键、HOLD、方向或其他超限数据。可用 --lossy 降级。");
                            if (unavailable) lane = block.Strings ? lane & 7 : lane == 6 ? 5 : lane == 7 ? 4 : 2;
                            target.Bytes[4] = (byte)((auto ? 0 : block.Strings && lane == 0 ? 16 : lane) | (block.Wail(e) ? 32 : 0));
                            target.Bytes[5] = auto ? (byte)1 : (byte)0;
                            Sequence.WriteShort(target.Bytes, 8, sound <= 65535 ? sound : 0);
                            Sequence.WriteShort(target.Bytes, 10, Math.Min(length, 65535));
                            target.Bytes[12] = block.Volume(e);
                        }
                    }
                    events.Add(target);
                }
                var result = Sequence.NewBlock(modern, block.Strings || (block.Kind == 1 && source.Blocks.Any(b => b.Editable && b.Strings)),
                    block.Kind, part, block.Level, events.ToArray());
                if (block == originalTiming) targetTiming = result;
                else charts.Add(result);
            }
            if (charts.GroupBy(b => new { b.Part, b.Level }).Any(g => g.Count() > 1))
                throw new InvalidDataException("转换后难度或乐器重复。");
            return Sequence.Combine(source.MusicId, targetTiming, charts.ToArray());
        }

        static uint Scale(uint value, int from, int to) { return checked((uint)Math.Round((double)value * to / from)); }

        internal static void WriteDtx(Document document, SequenceBlock chart, string output)
        {
            var sequence = ConvertSequence(document.Sequence, true, false);
            var block = sequence.Blocks.Single(b => b.Editable && b.Level == chart.Level && b.Part == (chart.Part == 3 ? 1 : chart.Part));
            var timing = sequence.Blocks.Single(b => b.Kind == 1);
            var grid = new BeatGrid(sequence, block);
            uint[] bars = grid.Marks.Where(m => m.Bar).Select(m => Scale((uint)Math.Round(m.Beat * block.BeatDivision), block.BeatDivision, 480)).Distinct().ToArray();
            if (bars.Length == 0 || bars[0] != 0) throw new InvalidDataException("DTX 需要从 0 开始的小节。");
            uint end = Scale(grid.Position(block.End), block.BeatDivision, 480);
            if (bars.Last() <= end) bars = bars.Concat(new[] { Math.Max(bars.Last() + 1, end + 1920) }).ToArray();
            if (bars.Length > 1001) throw new InvalidDataException("DTX 最多支持 1000 个小节。");
            var lines = new List<string> { "#TITLE " + Path.GetFileNameWithoutExtension(document.Name).Replace(";", ""),
                "#BPM 120" };
            var objects = new SortedDictionary<int, SortedDictionary<uint, int>>();
            Func<uint, int, int, bool> add = (beat, channel, id) =>
            {
                int at = Array.BinarySearch(bars, beat);
                if (at < 0) at = ~at - 1;
                if (at < 0 || at >= bars.Length - 1) throw new InvalidDataException("DTX 芯片超出小节网格。");
                int key = at * 256 + channel;
                SortedDictionary<uint, int> row;
                if (!objects.TryGetValue(key, out row)) objects.Add(key, row = new SortedDictionary<uint, int>());
                uint location = beat - bars[at];
                if (row.ContainsKey(location)) return row[location] == id;
                row.Add(location, id);
                return true;
            };
            string folder = Path.GetDirectoryName(Path.GetFullPath(output));
            var bank = document.SoundBanks[chart.Strings ? 1 : 0];
            if (bank == null && document.Bank != null)
            {
                var read = document.Bank(chart);
                if (read != null) bank = new SoundBank(read(), chart.Modern, document.Name);
            }
            string assetName = Path.GetFileNameWithoutExtension(output) + "-wav";
            string assetPath = Path.Combine(folder, assetName);
            if (Directory.Exists(assetPath)) throw new IOException("DTX 音频输出目录已存在 " + assetPath);
            lines.Add("#PATH_WAV " + assetName);
            var writes = new Dictionary<string, Pcm>();
            var keys = new Dictionary<Tuple<uint, byte>, int>();
            foreach (var e in block.Events.Where(block.IsNote))
            {
                uint beat = Scale(Bin.UInt(e.Bytes, 16), block.BeatDivision, 480);
                uint sound = block.Sound(e);
                byte volume = block.Volume(e);
                var pair = Tuple.Create(sound, volume);
                int tag;
                if (!keys.TryGetValue(pair, out tag))
                {
                    tag = keys.Count + 2;
                    if (tag >= 1296) throw new InvalidDataException("DTX 音色编号不足。");
                    keys.Add(pair, tag);
                    string name = EncodeId(tag) + ".wav";
                    var voice = bank == null ? null : bank.Find(sound);
                    if (voice != null)
                    {
                        writes.Add(name, bank.Decoder.Decode(voice));
                        lines.Add("#WAV" + EncodeId(tag) + " " + name);
                    }
                    if (voice != null || chart.Modern)
                    {
                        double linear = chart.Modern ? CustomNativeVolume.Amplitude(volume) *
                            (voice == null ? 1 : CustomNativeVolume.BankAmplitude(bank.Bytes, bank.RawVolume(voice))) : volume / 127.0;
                        lines.Add("#VOLUME" + EncodeId(tag) + " " + Math.Round(linear * 100, MidpointRounding.AwayFromZero).ToString(Invariant));
                    }
                    if (voice != null)
                    {
                        lines.Add("#PAN" + EncodeId(tag) + " " + Math.Round((bank.RawPan(voice) - 64) * 100.0 / 64).ToString(Invariant));
                    }
                }
                int lane = block.Lane(e);
                if (block.Auto(e))
                {
                    bool added = Enumerable.Range(0x61, 0x32).Where(DtxImport.AutoChannel).Any(channel => add(beat, channel, tag));
                    if (!added) throw new InvalidDataException("DTX 同时自动音色轨道不足。");
                    continue;
                }
                int track = block.Part == 0 ? DrumDtx[lane] : (block.Part == 1 ? DtxImport.GuitarChannels : DtxImport.BassChannels)[lane];
                if (!add(beat, track, tag)) throw new InvalidDataException("同一 DTX 轨道在同一位置有多个音符。");
                if (block.Wail(e)) add(beat, block.Part == 1 ? 0x28 : 0xa8, 1);
                if (block.Hold(e) > 0) add(Scale(grid.Position(e.Tick + (double)block.Hold(e)), block.BeatDivision, 480), block.Part == 1 ? 0x2a : 0x2b, 1);
            }
            int tempo = 0;
            foreach (var e in timing.Events.Where(e => timing.Type(e) == 1))
            {
                uint interval = Bin.UInt(e.Bytes, 52);
                if (interval == 0 || ++tempo >= 1296) throw new InvalidDataException("DTX BPM 定义超出范围。");
                lines.Add("#BPM" + EncodeId(tempo) + " " + (60000000.0 / interval).ToString("0.########", Invariant));
                add(Scale(Bin.UInt(e.Bytes, 16), timing.BeatDivision, 480), 8, tempo);
            }
            var backing = document.ReadBacking(chart);
            if (backing != null)
            {
                writes.Add("bgm.wav", backing);
                lines.Add("#WAV01 bgm.wav");
                add(0, 1, 1);
            }
            uint lastLength = 1920;
            for (int i = 0; i < bars.Length - 1; i++)
            {
                uint length = bars[i + 1] - bars[i];
                if (length == lastLength) continue;
                lastLength = length;
                lines.Add("#" + i.ToString("000", Invariant) + "02:" + (length / 1920.0).ToString("0.########", Invariant));
            }
            foreach (var row in objects)
            {
                int at = row.Key / 256;
                uint length = bars[at + 1] - bars[at];
                uint step = row.Value.Keys.Aggregate(length, (a, b) => Gcd(a, b));
                var cells = Enumerable.Repeat("00", checked((int)(length / step))).ToArray();
                foreach (var p in row.Value) cells[p.Key / step] = EncodeId(p.Value);
                lines.Add("#" + at.ToString("000", Invariant) + (row.Key % 256).ToString("X2", Invariant) + ":" + String.Concat(cells));
            }
            if (writes.Count != 0)
            {
                Directory.CreateDirectory(assetPath);
                foreach (var file in writes) file.Value.WriteWave(Path.Combine(assetPath, file.Key));
            }
            Editor.WriteFileAtomically(output, new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(String.Join(Environment.NewLine, lines))).ToArray());
        }

        static string EncodeId(int id) { const string chars = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ"; return "" + chars[id / 36] + chars[id % 36]; }
        static uint Gcd(uint a, uint b) { while (b != 0) { uint r = a % b; a = b; b = r; } return a; }
    }
}
