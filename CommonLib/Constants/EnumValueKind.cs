using System;

namespace Aloe.CommonLib.Constants
{
    public enum EnumValueKind
    {
        /// <summary>未設定／不明な値。</summary>
        Unknown = 0,

        /// <summary>null 値。</summary>
        Null = 1,

        /// <summary>int（整数）。</summary>
        Int = 2,

        /// <summary>float（単精度浮動小数）。</summary>
        Float = 3,

        /// <summary>decimal（10 進高精度）。</summary>
        Decimal = 4,

        /// <summary>bool（真偽値）。</summary>
        Bool = 5,

        /// <summary>string（文字列）。</summary>
        String = 6,

        /// <summary>byte（0–255）。</summary>
        Byte = 7,

        /// <summary>char（1 文字）。</summary>
        Char = 8,

        /// <summary>
        /// 配列 / リスト / セット / マップ / class など、
        /// 「参照型オブジェクト」全般（実装側でまとめて扱いたいとき用）。
        /// </summary>
        Object = 9,

        /// <summary>Immutable struct value; contains no heap object references.</summary>
        Struct = 10,

        /// <summary>VM-local Task identity, separate from ordinary Object handles.</summary>
        Task = 11,

        // 決定0081: 関数の型情報だけで使う配列の種類（実行時の値の Kind は Object）。enum の配列は IntArray。
        IntArray = 20,
        FloatArray = 21,
        BoolArray = 22,
        ByteArray = 23,
        CharArray = 24,
        StringArray = 25,
        // 決定0091（13c-1）: 要素がクラスのオブジェクト・interface・object・名前付きの箱の配列（直接WASMの型情報だけで使う）。
        ObjectArray = 26,
        // 決定0091（13c-2）: List・Set・Map（直接WASMの型情報だけで使う）。要素の型は FunctionInfo の型名で表す。
        List = 27,
        Set = 28,
        Map = 29,
        // 決定0097（第5項）: 要素が decimal・struct・例外・配列・List の配列（直接WASMの型情報だけで使う）。要素の型は ArrayGet の第2オペランドで表す。
        ReferenceArray = 30,

        // 以降は将来拡張用（Task / Pipe / Result など）
        // Pipe   = 12,
        // Result = 13,
    }
}
