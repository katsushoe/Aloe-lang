using Aloe.CommonLib;
using System;

namespace Aloe.CompilerLib
{
    /// <summary>
    /// Convenience API for compiling Aloe source directly to AloeBC bytes.
    /// </summary>
    public static class AloeCompilerBinaryExtensions
    {
        public static byte[] CompileToAloeBc(this AloeCompiler compiler, string source)
        {
            if (compiler == null) throw new ArgumentNullException(nameof(compiler));
            return AloeBcCodec.Write(compiler.Compile(source));
        }

        /// <summary>Decision 0058 phase 2: compiles an entry file and the files of its namespaces to AloeBC bytes.</summary>
        public static byte[] CompileFilesToAloeBc(this AloeCompiler compiler, string entryPath, AloeSourceOptions? options = null)
        {
            if (compiler == null) throw new ArgumentNullException(nameof(compiler));
            return AloeBcCodec.Write(compiler.CompileFiles(entryPath, options));
        }
    }
}
