using System;
using System.Collections.Generic;
using System.Linq;
using Aloe.CommonLib.Constants;

namespace Aloe.CommonLib
{
    /// <summary>
    /// 1 つの関数のメタ情報。
    /// - Name           : 関数名（デバッグ・エラーメッセージ用）
    /// - EntryIp        : モジュール全体の命令配列中で、この関数の先頭命令のインデックス
    /// - ParameterCount : 仮引数の数
    /// - LocalCount     : ローカル変数スロット数（引数を含める／含めないはコンパイラ側ルールに合わせる）
    /// </summary>
    public sealed class FunctionInfo
    {
        /// <summary>関数名（必須ではないがデバッグ用にあると便利）。</summary>
        public string Name { get; }

        /// <summary>
        /// モジュールの命令配列（Module.Code）中で、
        /// この関数の「最初の命令」が存在するインデックス。
        /// AloeVm はここを IP の初期値として使う。
        /// </summary>
        public int EntryIp { get; }

        /// <summary>パラメーター（引数）の個数。</summary>
        public int ParameterCount { get; }

        /// <summary>ローカル変数スロット数。</summary>
        public int LocalCount { get; }

        /// <summary>型付きシグネチャを持つか。false の場合 verifier は構造検証のみ行う。</summary>
        public bool HasTypeMetadata { get; }

        /// <summary>引数型。HasTypeMetadata=false の場合は空。</summary>
        public IReadOnlyList<EnumValueKind> ParameterTypes { get; }

        /// <summary>全ローカルスロット型（引数スロットを含む）。</summary>
        public IReadOnlyList<EnumValueKind> LocalTypes { get; }

        /// <summary>戻り値型。null は void。HasTypeMetadata=false の場合は未指定。</summary>
        public EnumValueKind? ReturnType { get; }

        /// <summary>
        /// 決定0091（13c-2）: 直接WASMで要素の型が要るローカルスロット（引数を含む）の完全な型名（例 "list:int[]"、
        /// "map:string[]|int[]"）。要らないスロットは null。空なら全スロットで型名なし。
        /// </summary>
        public IReadOnlyList<string?> LocalTypeNames { get; private set; } = Array.Empty<string?>();

        /// <summary>決定0091（13c-2）: 戻り値の完全な型名。要らない場合は null。</summary>
        public string? ReturnTypeName { get; private set; }

        /// <summary>型名を持つかどうか。</summary>
        public bool HasTypeNames => ReturnTypeName != null || LocalTypeNames.Any(name => name != null);

        /// <summary>型名を付けた写しを返します。localTypeNames の長さは LocalCount と同じです。</summary>
        public FunctionInfo WithTypeNames(IReadOnlyList<string?> localTypeNames, string? returnTypeName)
        {
            if (!HasTypeMetadata) throw new InvalidOperationException("Type names need type metadata.");
            if (localTypeNames == null) throw new ArgumentNullException(nameof(localTypeNames));
            if (localTypeNames.Count != 0 && localTypeNames.Count != LocalCount)
                throw new ArgumentException("LocalTypeNames must cover every local slot.", nameof(localTypeNames));
            return new FunctionInfo(Name, EntryIp, ParameterTypes, LocalTypes, ReturnType)
            {
                LocalTypeNames = localTypeNames.ToArray(),
                ReturnTypeName = returnTypeName
            };
        }

        public FunctionInfo(
            string name,
            int entryIp,
            int parameterCount,
            int localCount)
        {
            if (entryIp < 0)
                throw new ArgumentOutOfRangeException(nameof(entryIp));
            if (parameterCount < 0)
                throw new ArgumentOutOfRangeException(nameof(parameterCount));
            if (localCount < 0)
                throw new ArgumentOutOfRangeException(nameof(localCount));

            Name = name ?? string.Empty;
            EntryIp = entryIp;
            ParameterCount = parameterCount;
            LocalCount = localCount;
            HasTypeMetadata = false;
            ParameterTypes = Array.Empty<EnumValueKind>();
            LocalTypes = Array.Empty<EnumValueKind>();
            ReturnType = null;
        }

        public FunctionInfo(
            string name,
            int entryIp,
            IReadOnlyList<EnumValueKind> parameterTypes,
            IReadOnlyList<EnumValueKind> localTypes,
            EnumValueKind? returnType)
        {
            if (entryIp < 0) throw new ArgumentOutOfRangeException(nameof(entryIp));
            ParameterTypes = parameterTypes ?? throw new ArgumentNullException(nameof(parameterTypes));
            LocalTypes = localTypes ?? throw new ArgumentNullException(nameof(localTypes));
            if (LocalTypes.Count < ParameterTypes.Count)
                throw new ArgumentException("LocalTypes must include all parameter slots.", nameof(localTypes));

            Name = name ?? string.Empty;
            EntryIp = entryIp;
            ParameterCount = ParameterTypes.Count;
            LocalCount = LocalTypes.Count;
            HasTypeMetadata = true;
            ReturnType = returnType;
        }
    }
}
