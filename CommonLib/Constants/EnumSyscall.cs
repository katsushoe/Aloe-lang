using System;

namespace Aloe.CommonLib.Constants
{
    /// <summary>
    /// VM から呼び出すシステムコール ID 一覧。
    /// </summary>
    public enum EnumSyscall : int
    {
        /// <summary>
        /// スタックトップの値を文字列化して標準出力に書き出す。
        /// </summary>
        Print = 1,

        /// <summary>Request one normal budgeted GC pass.</summary>
        GCRequire = 2,

        /// <summary>Finish the requested GC cycle synchronously.</summary>
        GCFinish = 3,

        /// <summary>Run the Aloe tick barrier without performing physical GC work.</summary>
        Tick = 4,

        /// <summary>Set GC diagnostic logging on or off.</summary>
        GCSetDebug = 5,

        /// <summary>Read the current GC diagnostic logging flag.</summary>
        GCGetDebug = 6,

        /// <summary>Allocate an Aloe heap object. Pops fieldCount and class typeName, then pushes its stable handle.</summary>
        ObjectAllocate = 7,

        /// <summary>Read an object field. Pops fieldIndex and object handle, then pushes the field value.</summary>
        ObjectFieldGet = 8,

        /// <summary>Write an object field. Pops value, fieldIndex, and object handle.</summary>
        ObjectFieldSet = 9,

        // 10 (InstanceAsyncEnqueue) was removed with async and the CallBuffer (decision 0088); the number stays reserved.

        /// <summary>Synchronously execute a public instance property getter (decision 0124: with the same rights as a method).</summary>
        InstancePropertyGet = 11,

        /// <summary>Read one line from the host input and push it as a string.</summary>
        HostReadLine = 12,

        /// <summary>Sleep on the host for the requested number of milliseconds.</summary>
        HostSleep = 13,

        /// <summary>Create a buffered pipe. Pops the pipe type name and pushes a pipe handle.</summary>
        PipeCreate = 14,

        /// <summary>Write one value to a pipe. Pops value and pipe handle.</summary>
        PipeWrite = 15,

        /// <summary>Close a pipe. Pops the pipe handle.</summary>
        PipeClose = 16,

        /// <summary>Try to read one value. Pops pipe handle, pushes value then bool(hasValue).</summary>
        PipeTryRead = 17,

        /// <summary>Bind a filter function between an input and output pipe.</summary>
        PipeBindFilter = 18,

        // 19 (StaticAsyncEnqueue) and 20 (InstanceVirtualAsyncEnqueue) were removed with async (decision 0088); the numbers stay reserved.

        /// <summary>Pop count and primitive array type name, then count elements in reverse; push an array handle.</summary>
        ArrayCreate = 21,
        /// <summary>Pop index and array handle; push the element.</summary>
        ArrayGet = 22,
        /// <summary>Pop value, index and array handle; replace the element.</summary>
        ArraySet = 23,
        /// <summary>Pop array handle; push its fixed length.</summary>
        ArrayLength = 24,

        /// <summary>Pop target descriptor and reference; push the same live compatible handle or throw InvalidCastException.</summary>
        ObjectCast = 25,
        /// <summary>Pop target descriptor and reference; push a compatible handle or Null, then a success bool.</summary>
        ObjectTryCast = 26,

        /// <summary>Pop primitive descriptor and value; preserve a matching scalar or extract a matching box, otherwise throw InvalidCastException. Does not convert.</summary>
        PrimitiveCast = 27,
        /// <summary>Pop primitive type descriptor and value; push the same valid value or Null, then a success bool.</summary>
        PrimitiveTryCast = 28,

        /// <summary>Pop a valid primitive; allocate its immutable box and push the new heap handle.</summary>
        PrimitiveBox = 29,

        /// <summary>Pop primitive descriptor and live box; push its payload. Invalid references fail before extraction; the compiler clears the local only after success.</summary>
        PrimitiveUnbox = 30,
        /// <summary>Pop and return a live heap reference, otherwise throw InvalidReferenceException.</summary>
        ReferenceRequireLive = 31,
        /// <summary>Push the runtime invalid-reference marker without adding a Null constant to AloeBC.</summary>
        ReferenceInvalid = 32,
        /// <summary>Pop index and reference-array owner; clear that element following Tick/query rules.</summary>
        ReferenceArrayInvalidate = 33,
        /// <summary>Pop field index and owner; clear a reference field following Tick/query rules.</summary>
        ReferenceFieldInvalidate = 34,
        /// <summary>Pop field index and owner; read a reference field including its invalid marker.</summary>
        ReferenceFieldGet = 35,
        /// <summary>Append one element to a List while preserving its object identity.</summary>
        ListAdd = 36,
        /// <summary>Remove one indexed element from a List and shift later elements left.</summary>
        ListRemoveAt = 37,
        /// <summary>Add one unique value to a Set while preserving its object identity.</summary>
        SetAdd = 38,
        /// <summary>Remove one value from a Set while preserving its object identity.</summary>
        SetRemove = 39,
        /// <summary>Push whether a Set contains an exactly typed value.</summary>
        SetContains = 40,
        /// <summary>Remove every value from a Set while preserving its object identity.</summary>
        SetClear = 48,
        /// <summary>Merge unique values from another exactly typed Set.</summary>
        SetUnionWith = 49,
        /// <summary>Keep only values present in another exactly typed Set.</summary>
        SetIntersectWith = 50,
        /// <summary>Remove values present in another exactly typed Set.</summary>
        SetExceptWith = 51,
        /// <summary>Pop count, descriptor and key/value pairs; push a new Map handle.</summary>
        MapCreate = 41,
        /// <summary>Pop typed key and Map handle; push the associated value or throw for a missing key.</summary>
        MapGet = 42,
        /// <summary>Pop value, typed key and Map handle; insert or replace the value.</summary>
        MapSet = 43,
        /// <summary>Pop typed key and Map handle; remove the key if present.</summary>
        MapRemove = 44,
        /// <summary>Pop typed key and Map handle; push whether the key exists.</summary>
        MapContainsKey = 45,
        /// <summary>Pop Map handle; push its key count.</summary>
        MapCount = 46,
        /// <summary>Pop int index and Map handle; push the key at that insertion-order position.</summary>
        MapKeyAt = 47,

        /// <summary>Push a struct snapshot of the current frame's caught exception message and simple type name.</summary>
        CaughtExceptionInfo = 52,

        /// <summary>Pop registered Task type name; allocate an unconstructed Stopped instance.</summary>
        TaskAllocate = 53,
        /// <summary>Pop field index and Task identity; push the pooled field value.</summary>
        TaskFieldGet = 54,
        /// <summary>Pop value, field index and Task identity; update the pooled field.</summary>
        TaskFieldSet = 55,
        /// <summary>Pop Task identity; request Running eligibility for the next Tick.</summary>
        TaskStart = 56,
        /// <summary>Pop Task identity; request Stopped eligibility for the next Tick.</summary>
        TaskStop = 57,
        /// <summary>Pop Task identity or invalid marker; invalidate all aliases and release/defer its slot.</summary>
        TaskDelete = 58,
        /// <summary>Pop a live Task identity and push it unchanged; reject invalid/deleted references.</summary>
        TaskRequireLive = 59,
        /// <summary>Pop argument count, registered type name and arguments; construct synchronously and push Task.</summary>
        TaskConstruct = 60,
        /// <summary>Pop argument count, method name, arguments and Task; execute self synchronously or enqueue notification.</summary>
        TaskInvoke = 61,
        /// <summary>Delete Task; self deletion exits through tagged finally cleanup without resuming its body.</summary>
        TaskDeleteAndUnwind = 62,
        /// <summary>Decision 0060: pop a runtime constant name and push its value from the executing host.</summary>
        RuntimeConstant = 63,
        /// <summary>
        /// Decision 0063: pop argument count (0 = getter, 1 = setter), dispatch descriptor constant index,
        /// the setter value when present and the Object target; run the runtime type's accessor synchronously.
        /// </summary>
        InterfacePropertyDispatch = 64,
        /// <summary>Decision 0059: pop a type-chain constant index and an exception struct value; throw it.</summary>
        ExceptionThrow = 65,
        /// <summary>
        /// Decision 0059: pop field count and catch type-name constant index; push the caught thrown value
        /// as that exception type (its leading fields).
        /// </summary>
        CaughtExceptionValue = 66,
        // 67 (CallBufferSetErrorHandler) was removed with CallBuffer.onError (decision 0088); the number stays reserved.
        /// <summary>Decision 0065: pop a type-name set constant index and an exception value; push whether its TypeName is in the set.</summary>
        ExceptionTypeTest = 68,
        /// <summary>
        /// Decision 0065: pop field count, target type constant index, type-name set constant index and an exception value;
        /// push the value as the target type or throw InvalidCastException.
        /// </summary>
        ExceptionCast = 69,
        /// <summary>Decision 0065: bare throw in an error handler body; rethrow the exception the VM passed to the handler.</summary>
        ErrorHandlerRethrow = 70,
        /// <summary>
        /// Decision 0066: pop the LogLevel mask and a free-function index (-1 = clear_error_handler); register the
        /// reporting-only error handler outside Tick processing.
        /// </summary>
        ErrorHandlerSet = 71,
        /// <summary>
        /// Decision 0074: pop the exception flag (0/1), the exception value when the flag is 1, the message and the
        /// single LogLevel; write one line through the VM logger (aloe.log.log / log_ex).
        /// </summary>
        LogWrite = 72,
        /// <summary>Decision 0069: pop field count and type-name constant index; create the type's static state.</summary>
        StaticStateInit = 73,
        /// <summary>Decision 0069: pop field index and type-name constant index; push the static field.</summary>
        StaticFieldGet = 74,
        /// <summary>Decision 0069: pop value, field index and type-name constant index; write the static field
        /// (visible at once, decision 0088).</summary>
        StaticFieldSet = 75,
        /// <summary>Decision 0069: pop a reserved flag, type-name constant index, argument count, function index and
        /// arguments; run a synchronous static method or static property accessor while owning the type.</summary>
        StaticMemberInvoke = 76,
        /// <summary>Decision 0068: pop function index, schema constant (JSON: type, filter, stage, unwrap), output pipe
        /// and input pipe; bind a user filter whose output is pipe&lt;Result&lt;T&gt;&gt;.</summary>
        PipeBindResultFilter = 77,
        /// <summary>Decision 0076: pop the int exit code; stop the VM immediately (aloe.system.exit). Valid only in the
        /// main execution context outside Tick processing; no catch or finally runs.</summary>
        ProcessExit = 78,
        /// <summary>Decision 0080: pop an int, byte, char, float or decimal and push aloe.system.to_int(x); integer
        /// conversion truncates toward zero and a result outside int32 raises OverflowException.</summary>
        NumericToInt = 79,
        /// <summary>Decision 0080: pop an int, byte, float or decimal and push the nearest binary32 (to_float).</summary>
        NumericToFloat = 80,
        /// <summary>Decision 0080: pop an int, byte, char, float or decimal and push to_byte(x); outside 0..255 after
        /// truncation raises OverflowException.</summary>
        NumericToByte = 81,
        /// <summary>Decision 0080: pop an int, byte or char and push the UTF-16 code unit (to_char); outside 0..65535
        /// raises OverflowException.</summary>
        NumericToChar = 82,
        /// <summary>Decision 0080: pop an int, byte, float or decimal and push to_decimal(x); float uses its shortest
        /// round-trip decimal text. Outside the decimal range or a nonzero value rounded to zero raises OverflowException.</summary>
        NumericToDecimal = 83,
        /// <summary>Decision 0084: pop a reference (class instance, array, List/Set/Map or Task) and acquire its lock for
        /// the current execution context. Reentrant; waits while another context holds it. Null or invalid references raise
        /// InvalidReferenceException.</summary>
        LockEnter = 84,
        /// <summary>Decision 0084: pop a reference and release the innermost lock the current frame holds on it.</summary>
        LockExit = 85,
        /// <summary>Decision 0085: pop the namespace-qualified name of an extern static method and call the implementation
        /// the host registered under that name with the current frame's arguments; push its result unless it returns void.
        /// A host exception becomes HostException.</summary>
        HostCall = 86,
        /// <summary>Decision 0088 step 5a: pop the argument count, a dispatch descriptor constant index
        /// ("Class=index;Class=@index", '@' marking an async implementation), the arguments and the target object. Calls the
        /// implementation of the target's runtime class at once, or enqueues it when that implementation is async.</summary>
        InstanceDispatchCall = 87,
        /// <summary>Decision 0094: pop the argument count, the arguments and a function value (an Object of type
        /// "&lt;function&gt;" whose field 0 is the function index and whose other fields are the captured values). Calls the
        /// function with the captured values followed by the arguments. A null function value raises VmException.</summary>
        FunctionValueCall = 88,
        /// <summary>Decision 0094 part 2: pop the argument count, the arguments, a function value and its owner (the
        /// object whose guarded function field was read). A guarded function value ("&lt;guarded-function&gt;") receives the
        /// owner as this before its captured values; any other function value is called as by FunctionValueCall.</summary>
        FunctionValueCallWithOwner = 89,
        /// <summary>Decision 0097 item 3: pop a type name and a reference or struct value; push the text print shows for it.
        /// An invalid reference gives "null", an empty type name the runtime type name of the object.</summary>
        TypeNameText = 90,
        /// <summary>Decision 0104: pop an array's runtime name prefixed with "array:" and leave the array below it, which
        /// becomes an object. Only code compiled for direct WASM uses it; there the array is wrapped in a record whose
        /// element 0 is that name, so print and the casts see the array's type. The VM keeps the reference unchanged.</summary>
        ArrayToObject = 91,
        /// <summary>Decision 0120: pop a string and push Integer.Parse(s), an int. A string that is not a number raises
        /// FormatException, a number outside int32 raises OverflowException.</summary>
        IntegerParse = 92,
        /// <summary>Decision 0120: pop a string and push Byte.Parse(s), a byte; a sign is not accepted.</summary>
        ByteParse = 93,
        /// <summary>Decision 0120: pop a string and push Float.Parse(s), the nearest binary32 (ties to even). A result that
        /// is not finite, or a nonzero number that would become zero, raises OverflowException.</summary>
        FloatParse = 94,
        /// <summary>Decision 0120: pop a string and push Decimal.Parse(s), rounded half to even to the decimal's digits.</summary>
        DecimalParse = 95,
        /// <summary>Decision 0123: pop an array's runtime name, an int length and the first value of every element; push the
        /// new array. The value of a reference element is null, an invalid reference. A length outside
        /// 0..AloeArrayLimits.MaxNewLength raises ArgumentException.</summary>
        ArrayNew = 96,
        /// <summary>Decision 0123: pop a value and an array, and set every element of the array to the value.</summary>
        ArrayFill = 97,

        // 将来拡張:
        // WriteStderr = 2,
        // GetTime     = 3,
    }
}
