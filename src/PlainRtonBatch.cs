using System;
using System.IO;
using System.Threading;
using RtonTool;

namespace AssetEditor
{
    internal static class PlainRtonBatch
    {
        internal static string InputDescription(bool toJson) { return toJson ? "RTON / DAT" : "JSON"; }

        internal static string SuggestOutput(string source, bool toJson)
        {
            return FileBatch.SuggestOutput(source, toJson ? ".json" : ".rton", path => Accepts(path, toJson),
                name => OutputName(name, toJson));
        }

        internal static string OutputName(string input, bool toJson)
        {
            if (toJson) return FileBatch.HasExtension(input, ".dat") ? input + ".json" : Path.ChangeExtension(input, ".json");
            string baseName = input.Substring(0, input.Length - ".json".Length);
            if (FileBatch.HasExtension(baseName, ".dat") || FileBatch.HasExtension(baseName, ".rton")) return baseName;
            return baseName + ".rton";
        }

        internal static BatchProgress Run(string source, string destination, bool toJson,
            IProgress<BatchProgress> progress, IProgress<string> messages, CancellationToken token)
        {
            return FileBatch.Run(source, destination, path => Accepts(path, toJson), InputDescription(toJson),
                name => OutputName(name, toJson), (path, bytes) => Convert(path, bytes, toJson), progress, messages, token);
        }

        private static bool Accepts(string path, bool toJson)
        {
            return toJson ? FileBatch.HasExtension(path, ".rton") || FileBatch.HasExtension(path, ".dat") : FileBatch.HasExtension(path, ".json");
        }

        private static byte[] Convert(string path, byte[] input, bool toJson)
        {
            if (!toJson) return RtonJson.Encode(input);
            if (input.Length < 13 || BitConverter.ToUInt32(input, 0) != 0x4e4f5452)
                throw new InvalidDataException("请选择以 RTON 开头的明文 RTON v1 文件。");
            return RtonJson.Decode(input, FileBatch.HasExtension(path, ".dat"));
        }
    }
}
