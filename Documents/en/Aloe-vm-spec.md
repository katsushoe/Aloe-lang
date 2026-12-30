# AloeVM Specification

edit-version: 79\
edit-date: 2026-12-30T05:00:36+09:00

(Draft as of now. The contents may change or be extended in the future.)

## Chapters

- [0. Overview](#vm-ch0)
- [1. Execution model](#vm-ch1)
- [2. VM value model](#vm-ch2)
- [3. Call stack and frames](#vm-ch3)
- [4. Heap and memory management](#vm-ch4)
- [5. Pipes / filters](#vm-ch5)
- [6. AloeBC binary format](#vm-ch6)
- [7. Instruction set & WASM](#vm-ch7)
- [8. Object / lock / Tick execution model](#vm-ch8)
- [9. Open issues / TODO](#vm-ch9)

<a id="vm-ch0"></a>

## 0. Overview

AloeVM is a **stack-based virtual machine** designed for executing the Aloe language.\
This document defines:

- Execution model (stack machine / frame structure)
- VM-level value model (primitives, structs, classes, enums, pipe/filter, etc.)
- Heap and memory management policy
- Representation of pipes / filters on the VM
- AloeBC (Aloe bytecode) binary format
- Policy for mapping to WebAssembly (WASM)

> AloeVM assumes two runtime implementations:
>
> - C# implementation (VM running on .NET)
> - WASM-native implementation (code compiled directly to WASM by `aloe2wasm`)
>
> This specification primarily defines the behavior of “C# VM implementation + AloeBC”.\
> For WASM, the policy is to “map the instruction set almost 1:1” and “delegate GC to the WASM runtime”.

<a id="vm-ch1"></a>

## 1. Execution model

### 1.1 Stack machine model

- The VM is a stack machine centered around an **operand stack**.
- Arithmetic and comparison instructions take values from the top of the stack and push the result back.
- Local variables and arguments are stored in a **per-frame local area**.

### 1.2 Execution unit

- The execution unit is a function / method invocation. Synchronous calls execute immediately on the current VMThread.
- Every method call, including a call to a public method of another Object, runs at the call site on the current VMThread (decision 0088).
- `main()` is a special Root / Tick Driver rather than an ordinary method.
- `tick()` calls `run()` of each running Task once, in source order (decision 0088).
- Each function is registered in the AloeBC function table with code offset, local count, argument count, exception-handler references, and related metadata.

### 1.3 Exception handling model

- Aloe’s `try / catch / finally` is lowered to an exception handler table at the VM level.
- Exceptions are treated as **object references** in the VM, and the stack is unwound when an exception is thrown.
- In the WASM implementation, exceptions are mapped to the host’s exception model or to a combination of multi-value returns and error codes.\
  The format of the exception handler table is defined in section 6.6.

### 1.4 Execution modes

- **VM execution mode**:
  - The C# VM implementation directly loads AloeBC and interprets or JIT-compiles the instructions.
- **WASM-native mode**:
  - `aloe2wasm` converts AloeVM instruction sequences almost 1:1 into WASM instructions and AloeVM itself does not exist.
  - GC and low-level memory management are delegated to the WASM runtime.

<a id="vm-ch2"></a>

## 2. VM value model

### 2.1 Categories of VM values

Conceptually, values handled on the VM are divided into the following categories.

| Category | Examples | Notes |
| --- | --- | --- |
| Integer (int32) | `int`, `enum`, `bitfield enum` | 32-bit signed integer. Enums are always int-based. |
| Other integers | `byte` | May be packed and treated internally as int32. |
| Floating-point | `float` | IEEE 754 binary32 (`float`); floating-point operations round to binary32 precision. |
| decimal | `decimal` | 128-bit approximate representation with precision comparable to C# `decimal` (implementation-dependent). |
| bool | `bool` | Internally 1 byte or int32. Comparison instructions may reuse those for int. |
| char | `char` | One 16-bit UTF-16 code unit. Surrogate code units are representable, so one `char` does not necessarily represent one Unicode scalar value. |
| Object reference | `class` instances, `string` | Handle to a heap object (e.g., 64-bit ID). |
| Struct | `struct` | On the VM it is treated as a “blob of value” and always handled as an inline value (no common boxed heap object). |
| pipe | `pipe<T>` | Has a dedicated VM tag. Implementation may use OS pipes / sockets, etc. |
| filter | `filter Foo` | Has a dedicated VM tag. Wrapper of function and connection information. |

> **enum / bitfield enum** are represented as **int32** on the VM.\
> bitfield enums are limited to 0–31 bits (maximum 32 bits).

### 2.2 AloeObject and heap objects

In the C# VM implementation, heap objects are identified by an **object ID** (e.g., a 64-bit integer).

- Objects as values in the VM:
  - On the stack or in locals, only an `objectId: long` (an **AloeObject**) is stored.
- The memory manager maintains the mapping from object ID to metadata, including:
  - Field list (reference slot definitions) for classes/structs
  - Value slots per field (primitive values or other object IDs)
  - Final field layout after trait composition
- Structs can be handled under the same framework:
  - A struct instance is always placed inline as part of a parent object / array / stack frame.
  - From the VM’s perspective, a struct itself is never managed as an AloeObject on the heap and **boxing is not performed**.
  - Classes/arrays that contain structs are AloeObjects placed on slots as usual.

### 2.3 VM tags for pipe / filter

- `pipe<T>` and `filter` use **dedicated VM value tags** distinct from class instances.
- For easier WASM mapping, the internal representation should be structured so that it can be mapped to WASM “ref types” (e.g., `externref` / `funcref` / `anyref`).
- A pipe holds information such as “tail buffer + reference to synchronization objects”, and a filter holds “bound handler function + in/out metadata”, etc.

### 2.4 Struct layout and alignment

Structs are always treated as inline values on the VM, and their memory layout follows the rules below.

- Field layout (there is no annotation to change it, decision 0118):
  - Fields are laid out in the **same order as declared in source**.
  - The starting offset of each field is aligned to an **8-byte boundary** from the beginning of the struct. Padding bytes are inserted as needed after the previous field.
  - The total struct size may also be padded to a multiple of 8 bytes.
- Arrays of structs:
  - Array elements are placed **contiguously with struct-size stride**. An array with `N` elements occupies `N × sizeof(Struct)` bytes of continuous memory.
  - This layout allows bulk operations (e.g., `memcpy`) on large numbers of structs such as 3D vectors.

> Structs do not implement interfaces and are treated as simple value types that are not subject to virtual dispatch from the VM’s point of view.\
> Method calls are represented as “normal functions taking the struct as an argument”, so there is no calling convention that relies on boxing.

<a id="vm-ch3"></a>

## 3. Call stack and frames

### 3.1 Frame structure

Each function call creates a frame, which contains at least the following:

- Return address (PC of the next instruction to execute)
- Link to the previous frame
- Local variable area
- Arguments area
- Temporary value slots (if needed)

### 3.2 Calling convention (overview)

- Call instructions (e.g., `CALL`) are executed with arguments already pushed on the stack.
- After frame creation, arguments are moved to the local area (or left on the stack and accessed by index).
- The return value is pushed as a single value on top of the stack.
- Void functions do not push a return value.

### 3.3 Exception frames

- Based on the exception handler table, the VM decides how far to unwind the stack.
- After unwinding, control jumps to the beginning of the catch block and passes the exception object to a local or the stack.

<a id="vm-ch4"></a>

## 4. Heap, references, and lifetime management (C# VM implementation)

> <a id="array-runtime-subset"></a>2026-10-13 array prototype: primitive, string, enum and struct arrays use ordinary Aloe heap handles and fixed field counts; aliases share the handle. Built-in SYSCALL 21 ArrayCreate pops count, type-name string, then count elements in reverse order and pushes a handle; 22 ArrayGet pops index and handle and pushes one element; 23 ArraySet pops value, index and handle and writes one element; 24 ArrayLength pops handle and pushes length. Names are int[], bool[], byte[], char[], float[], decimal[], string[] enum:\<Name>[] or struct:\<Name>[]. Enum descriptors require a nonempty identifier (letter/underscore first, then letters/digits/underscores). Enum elements use signed int32; compiler nominal checks distinguish enum types, while the runtime validates only descriptors, int kind and range, without enum tags or declaration lookup. Operations validate live array handles, bounds, exact element kinds, signed-int32 int values and finite binary32 float values; an index out of range raises IndexOutOfRangeException and other invalid operands raise VmException. Reads return the current state and writes are visible at once, also inside property getters (decisions 0088 and 0124). These internal operations need no host capability and reuse the existing Syscall/AloeBC encoding. Direct WASM arrays follow decision 0081; class/object array guards are described below. See [the prototype decision](../decisions/0001-basic-array-subset.md). Struct descriptors use the same identifier-shape rule; create/get/set require Struct snapshots with matching TypeName. Existing immutable, reference-free snapshots preserve independent value copies and require no indirect GC edges. Element replacement shares the array handle through aliases, but leaves previous snapshots unchanged; field-layout validation follows existing struct construction/source checks. Nested arrays append [] to the inner runtime descriptor, e.g. int[\][] or struct:Point[\][]; create/get/set require a live Object array handle with the exact inner descriptor (parent name without its last []). Null, wrong-type/rank and dead handles are rejected. Array fields use existing counted strong reference edges, including duplicate elements. Replacement updates those edges at once (decision 0088). GC follows outer-to-inner edges, so an outer root retains otherwise unrooted children. Each level has an independent fixed length; Syscall IDs, opcode and AloeBC encoding remain unchanged. String array descriptors are string[] and nested forms such as string[\][]. Leaf create/get/set requires String values; Null, chars and other kinds are rejected. Elements use the existing immutable managed AloeValue.String representation, without Aloe ObjectIds or outgoing object-reference edges. Array handle sharing, bounds and nested-array strong edges remain unchanged. Class leaf descriptors use class:\<Base>|\<Derived>[] (or class:\<Name>[]), with a nonempty, unique list of valid identifiers. Create/get/set require a live Object whose heap TypeName exactly matches one listed name. The compiler supplies the closed inheritance allowlist; raw bytecode/runtime callers supply this descriptor contract, without an independent VM inheritance table or authenticity check. The object[] descriptor requires any live Aloe heap Object handle; Null, scalar/string/struct/pipe values are rejected. Repeated [] forms require exact child descriptors as for other nested arrays. Class/object elements create ordinary counted strong edges; generic object-array cycles use existing SCC/reference-group GC, whose transitive reclamation may take successive passes. Syscall IDs/opcodes/codec, Tick/query and instance-state initialization rules are unchanged.

> <a id="list-runtime-subset"></a>List runtime descriptors retain the legacy names for ordinary arrays and leaf Lists: int[\][] and list:int[]. A nested level uses nested:list:\<child> or nested:array:\<child>; examples include nested:list:list:int[] for int()() and nested:array:list:int[] for int()[] (array-of-List). Each nested element must be a live Object handle whose TypeName exactly matches the child descriptor. Existing ArrayCreate/Get/Set/Length Syscalls validate each level and reuse counted strong heap edges and GC. No opcode, Syscall ID or codec layout changes; older runtimes reject the new descriptors. See [the nested collection decision](../decisions/0012-nested-list-collections.md).

> <a id="object-equality-runtime"></a>Object equality prototype: CmpEq/CmpNe compare two Object payloads by stable ObjectId, without reading the heap or testing liveness. Equal IDs represent the same reference even after GC relocation; class fields, array contents and class names are not compared. The raw runtime different-kind false and Null/Null true rules remain unchanged. Object ordering is unsupported. The CMP instructions do not take Struct values; the compiler compares structs with a generated function ([decision 0107](../decisions/0107-struct-setters-and-equality.md)). No opcode/codec, reference-graph, allocation or Tick-state changes are introduced. See [the identity decision](../decisions/0002-object-identity-equality.md).

### 4.1 Slot-based heap layout

- A **Heap Slot** in the C# VM is fixed at **8 bytes** and is the minimum allocation unit and placement boundary for heap storage within a Bank.
- An Object's occupied size is its actual data size rounded up to an 8-byte boundary. For example, an Object containing 20 bytes of actual data occupies 3 Heap Slots = 24 bytes, leaving the final 4 bytes as padding / unused space.
- The C# VM may manage the heap using size-class arenas such as 8 / 16 / 32 / 64 / 128 / 256 / 512 / 1024 bytes. A size class classifies Objects and is distinct from the Heap Slot size.
- Each arena may be divided into **Banks**, which are the physical allocation and release units. A Bank is a contiguous region containing multiple Heap Slots.
- Heap Objects are identified by ObjectId / Handle and occupy contiguous Heap Slots within a Bank. ObjectId / Handle is independent of the physical Bank / Heap Slot location.
- Object starting positions within a Bank are always aligned to an 8-byte boundary. The Object table may represent physical location as a Bank plus Heap Slot index.
- Exact Bank sizes, Heap Slot counts, and free-list structures are implementation details.
- <a id="heap-large-objects"></a>There is no limit on the number of elements of an array, List, Set or Map, or on the size of any heap Object, other than the memory available to the host. In the C# VM an ordinary Bank holds 128 Heap Slots; an Object that needs more slots (for example a List, Set, Map or array of more than 128 elements) gets a dedicated Bank of its own whose capacity is the next power of two. A growing or shrinking collection that stays above 128 slots is resized in place while it fits that capacity, and otherwise moves to a new dedicated Bank. Objects of 128 slots or fewer never use a dedicated Bank. A dedicated Bank is released when its Object is reclaimed at a `tick()` safepoint or moves out of it (CR-2026-12-08). A change to a List, Set or Map still copies the whole collection, so each change costs time proportional to its size.
- The **Heap Slot** defined in this section is distinct from local slots or value slots on the VM stack / call frame.

### 4.2 Object table and Runtime metadata

An Object table maps ObjectId to physical location and Runtime metadata.

- Arena / slot position / object size / type metadata.
- The field array that holds the current state of the Object (one array per entry, decision 0088).
- Lifetime metadata including Reference Count, Reference Group Handle, Reference Dirty, and Destruction Candidate state.
- In the current C# reference-VM prototype, class instance field values are kept as runtime metadata on the Object table entry. At least one physical Heap Slot (8 bytes) is reserved per field, and writes to Object Reference fields update the object's outgoing reference edges at the same time.
- The prototype compiler lowers `new Type(args)` to Object allocation followed by a synchronous `construct(...)` call frame; the Object Reference is returned to the caller only after the constructor completes. `this.field` reads/writes inside constructors lower to internal Object-field runtime operations.
- In the current C# reference VM class subset, Object field values and class type-name metadata are stored in the Object table entry as instance state / type metadata. Property getters and private/protected instance methods execute synchronously as ordinary VM call frames, receiving the implicit `this` Object Reference as their first argument. Public methods and property setters run the same way at the call site (decisions 0047 and 0088).

### 4.3 Reference Counting and Reference Groups

- **Reference Counting** is the basic lifetime mechanism for Object References.
- A Strongly Connected Component in the Object Reference Graph is a **Reference Group** with a unique Group Handle.
- References between Objects inside the same Reference Group do not count as External References keeping the Group alive.
- References entering a Group member from outside the Group are counted as Group External References.
- A Group whose External Reference Count reaches 0 becomes a Destruction Candidate.
- Per-Object Reference Count data may also be retained for Group split / dissolve, debugging, and reference recalculation.

### 4.4 Committed / Volatile lifetime of Reference members (removed by decision 0088)

> <a id="lock-reference-members"></a>Decision 0083: removed in migration step 5 together with Volatile State. Step 5c (decision 0088, 2026-12-08) removed it: a Reference member write replaces the old edge at once. The list below remains only as a record of the removed model.

- Object Reference members follow the same Committed / Volatile rules as other members.
- If a Reference member changes during a Tick, the owner Object sees the Volatile Reference while external Properties continue to observe the Committed Reference until Tick end.
- When Committed Reference and Volatile Reference differ, both referenced Objects remain alive until Tick end.
- After Tick Commit, the Volatile Reference becomes the new Committed Reference and the old Committed Reference is released.

### 4.5 Reference Graph / Group updates

- Reference Graph and Reference Group maintenance is normally performed at Tick boundaries.
- An Object / Group whose reference-typed members changed may be marked **Reference Dirty**.
- Tick-end processing may prioritize Dirty regions; a full SCC analysis of the entire Object Graph on every Tick is not required.
- A new edge may merge SCCs into one Group, while removing an edge may split a Group.
- Map class/object values use the existing collection Strong Reference machinery. Further detailed treatment of Object References stored through Array / List / struct remains an open issue.

### 4.6 Destruction Candidates and Runtime Temporary References

> <a id="lock-temporary-references"></a>Decision 0083: migration step 4 replaced the stack-reference rule by 4.11 (deferred reference counting).

- An Object / Reference Group whose Reference Count reaches 0 is not freed immediately; it is first marked as a Destruction Candidate.
- Destruction occurs after safety checks during Tick-end processing, including Runtime Temporary References.
- Object References on the VM stack and running method arguments are Runtime Temporary References considered by lifetime calculation.
- Weak References are not part of the initial specification.

### 4.7 Bank placement and evacuation

- Object allocation uses arena / Bank / slot storage selected by size class.
- Objects belonging to the same Reference Group should, where practical, be placed in the same Bank or in a small number of Banks. This is a placement policy for improving Group-level reclamation and locality; a Reference Group is still allowed to span multiple Banks.
- If every Object in a Bank is reclaimable and no Runtime Temporary Reference keeps any Object in that Bank alive, the Bank may become a FreeBlock candidate without freeing its slots individually.
- If a low-occupancy Bank is retained only by a small number of live Objects, those Objects may be **evacuated** to available slots in another Bank so that the source Bank becomes empty and can be released as a whole.
- ObjectId / Handle remains unchanged across movement. Moving an Object updates only its Bank / slot location in the Object table, so references in other Objects or on VM stacks do not require bulk rewriting.
- A high-occupancy Bank may be retained as-is or compacted in place instead of being evacuated.
- Physical-memory optimizations must not change the observable Object state or Reference lifetime semantics.

### 4.8 Three GC phases

The C# VM advances these three physical-GC phases only when GC work is explicitly requested, such as by `GC.require()` or `GC.finish()`; they do not run at Tick boundaries. Tick-boundary Reference Graph / Reference Group maintenance is separate.

1. **Plan phase**
   - Inspect Reference Groups, External References, Runtime Temporary References, Destruction Candidates, and Bank occupancy.
   - Select sweep targets, evacuation source Banks, destination Banks, and FreeBlock candidates.
   - The planner may prioritize plans that reclaim more Banks or bytes for less movement.
   - The Plan phase normally does not change physical Object locations.
2. **Sweep / Move phase**
   - According to the Plan, mark dead slots Available and move required live Objects to other Banks.
   - Update the Object table physical location after each Object move.
   - When the movement budget for a GC work step is exhausted, Move processing may stop and the unfinished Plan may continue on a later explicit GC work step.
3. **FreeBlock phase**
   - After Sweep / Move, detach Banks / backing blocks containing no live Objects from the allocator and return their physical memory as a whole.
   - A Bank that still contains any live Object must not be freed as a block.

### 4.9 GC work-step budgets

- GC must not move an unbounded amount of memory in a single GC work step. Sweep / Move must have a finite per-work-step movement budget.
- At minimum, either the number of moved Objects or the number of moved bytes is limited per work step; an implementation may limit both.
- For example, an implementation may cap movement at 256 Objects per GC work step, but the concrete limits are implementation- and runtime-configuration-dependent.
- The Plan phase may also use a budget such as scanned Banks, processed Objects, or elapsed work so that one GC work step does not fully rescan a large heap.
- Evacuation may span multiple GC work steps when a budget is reached. Handles for Objects already moved must remain valid during such intermediate states.
- Releasing a completely dead Bank without moving Objects does not consume the Object movement budget.

### 4.10 Memory management in the WASM implementation

> A WASM-native implementation may delegate physical GC / allocation to the WASM execution environment.\
> It must still preserve Aloe's observable Object ownership and Tick-boundary reference/lifetime semantics.

<a id="lock-lifetime"></a>

### 4.11 Lifetime under the lock model (decision 0083)

This section replaces 4.4 and the stack-reference rule of 4.6.

<a id="lock-lifetime-step4"></a>**Migration step 4 (decision 0087, implemented 2026-12-08).** The VM meets the rules below with the mechanisms it already has:

- Only references from object fields and array elements are counted; references on stacks and in locals are examined only when objects are reclaimed.
- Instead of an index and a generation number, a reference is a 64-bit object number that is never reused, so a freed number never refers to another object and any access to it raises `InvalidReferenceException`. Changing to an index with a generation number remains a possible speed optimization that does not change behavior.
- The compiler emits no slot maps; the VM finds references by the reference tag on each stack and local value.
- Cycles are handled as Reference Groups. At the end of `tick()`, the VM frees every group that no other group, host reference or runtime root (stacks, pipes, Tasks) reaches, repeating in the same `tick()` while a freed group was the last holder of another group. Objects are freed, never moved. If the heap lifetime state has not changed since the previous safepoint, the reference graph is not examined.
- `delete x;` still invalidates only the variable `x` (decision 0007); aliases stay usable, and the object is freed at the first safepoint after its last reference goes away.

<!-- -->

- Only references held in fields, array elements and globals are reference-counted. Locals, arguments, temporaries and function calls do not change counts (deferred reference counting). This replaces the rule in 4.6 that references on the VM stack are counted.
- An object whose count reaches 0 goes into a candidate table. At a safepoint the VM scans the reference-typed slots of every Task stack, using slot maps emitted by the compiler, and frees only the candidates that nothing refers to. If the candidate table is empty, the scan is skipped.
- A reference is a pair of an object-table index and a generation number. Freeing an entry marks the object as no longer needed and advances the generation. Every access compares the generation; a mismatch, a marked object or freed storage raises `InvalidReferenceException`. A freed entry is reused only after the safepoint.
- Where the compiler proves the same reference was checked just before, the comparison may be skipped.
- There are no raw pointers, no weak references and no explicit free.
- The object-table entry gains lock bookkeeping, created the first time the object is locked (8.17). Migration step 5 (decision 0088) removed Volatile State, dirty-field overlays and CallBuffer metadata; each entry keeps one field array.
- Direct WASM relies on WasmGC references, which never dangle, so it needs no generation check (4.10).

<a id="vm-ch5"></a>

## 5. VM representation of pipes / filters

### 5.1 `pipe<T>`

- Represented as a value with a dedicated **PIPE** tag at the VM level.
- Internally, it is assumed to hold:
  - A buffer (ring buffer / queue)
  - Synchronization primitives (locks / condition variables, etc.)
  - Type information for the elements (reference to runtime type info)
- The implementation must be thread-safe so that multiple threads can access it without corruption.
- Possible implementations:
  - OS pipes / sockets
  - Ring buffers on memory-mapped files

### 5.2 `filter`

- A filter is represented as a value with a dedicated FILTER tag.
- Conceptually, a filter value is a struct containing:
  - A pointer to a bound function
  - Metadata of in/out types
- User-defined filters can be represented using the same mechanism.

### 5.3 Execution model of pipeline statements

```aloe
A | filter(F) | B;
```

- The VM expands this statement into a sequence of “connection construction instructions”.
- A typical flow:
  - Resolve the output pipe of `A`.
  - Create an instance of `filter(F)` and start `bound(input, output)` as a separate task/thread.
  - Connect the output pipe to `B`.
- Implementations may optimize by executing multiple filters sequentially on a single thread.

### 5.4 Pipe lifecycle and VM instructions

Pipes are treated at the VM level as having roughly four lifecycle phases: **creation** → **connection** → **disconnection** → **deletion**. Each phase is manipulated by instructions in the “pipe / filter / connection category (category ID = 0x0A)”.

- **Creation phase**
  - Allocate a new pipe instance and initialize its buffer and synchronization objects.
  - Representative instruction (example):
    - `PIPE_NEW`:
      - Takes element-type ID, buffer size, option flags, etc. as operands.
      - Pushes a pipe handle (PIPE-tagged VM value) on the stack as the result.
- **Connection phase**
  - Connect producers / consumers / filters to an existing pipe.
  - Representative instructions (examples):
    - `PIPE_BIND_PRODUCER`:
      - Binds a producer-side endpoint (method/task) to a pipe handle.
    - `PIPE_BIND_CONSUMER`:
      - Binds a consumer-side endpoint to a pipe handle.
    - `PIPE_CONNECT`:
      - May be defined as a high-level instruction that connects multiple pipes and filters together as a pipeline.
- **Disconnection phase**
  - Detach producers / consumers / filters from a pipe and stop new data from flowing in or out.
  - Representative instruction (example):
    - `PIPE_DISCONNECT`:
      - Detaches a specified endpoint from a pipe.
      - How to handle data still present in the buffer (discard or drain) is an implementation policy.
- **Deletion phase (Delete / Close)**
  - Close the pipe and release related buffers and synchronization objects.
  - Representative instruction (example):
    - `PIPE_CLOSE`:
      - Closes a pipe handle; once it becomes unreachable from the GC’s point of view, the heap object for the pipe becomes a candidate for reclamation.
  - Language-level `delete` and implicit closes at the end of `with` blocks are compiled to these instructions.

> Code acting as producer / consumer is typically expressed as a combination of “normal function/method + thread (or task)”.\
> If needed, control-only instructions like `PRODUCER_START`, `PRODUCER_STOP`, `CONSUMER_START`, `CONSUMER_STOP` may be added in category 0x0A.

### 5.5 Cooperative scheduler of the C# reference VM

- The C# reference VM runs main and every bound filter as separate **execution contexts** inside a single VM thread. Each context owns its call frames and evaluation stack, which are saved and restored when the context is switched.
- Runnable contexts are kept in a FIFO queue. A context runs for at most a fixed instruction quantum (currently 1024 instructions) and is then re-queued at the tail. A context is never queued twice.
- A write to a full bounded pipe suspends the writer until a reader removes a value or the pipe is closed. A read from an empty, open pipe suspends the reader until a value arrives or the pipe is closed.
- Returning from the outermost frame of a context completes only that context. It does not stop other contexts. The value left by main is the program result.
- If no context is runnable while some context is still unfinished, the VM reports `Pipe scheduler deadlock` with the number of stalled contexts and the number of blocked readers / writers.
- Property getters and the instance calls drained by `tick()` run synchronously inside a single SYSCALL and cannot be suspended. A pipe operation that would block inside such a call is a VM error. Non-blocking pipe operations are allowed there.
- Frame locals and evaluation-stack values of suspended contexts are GC roots.

<a id="vm-ch6"></a>

## 6. AloeBC binary format

### 6.1 Overall structure

AloeBC (Aloe Byte Code) is a binary format that stores compile results for AloeVM.

### 6.2 Header

| Offset | Size | Field | Contents |
| --- | --- | --- | --- |
| 0 | 6 bytes | Magic | ASCII string `"ALOEBC"` |
| 6 | 1 byte | VersionMajor | Major version |
| 7 | 1 byte | VersionMinor | Minor version |
| 8 | 1 byte | VersionBuild | Build number |
| 9 | 1 byte | Reserved | Reserved (fixed 0) |
| 10 | 4 bytes | HeaderSize | Total size of the header (little-endian) |
| 14 | 4 bytes | ConstPoolOffset | Offset to the constant pool |
| 18 | 4 bytes | TypeTableOffset | Offset to the type table |
| 22 | 4 bytes | FuncTableOffset | Offset to the function table |
| 26 | 4 bytes | CodeSectionOffset | Offset to the code section |

The assumed endianness is **little-endian**.

#### 6.2.1 C# reference implementation 0.1 section profile

> The current C# reference implementation provides an `AloeBcCodec` prototype profile before the final TypeId-based encoding is completed. It uses a fixed 10-byte header followed by self-describing sections. The purpose of this profile is to establish compiler/VM round-trip, verifier integration, and format validation first; it is intended to converge on the canonical TypeId model described in section 6.4.

```
Header:
  Magic        6 bytes "ALOEBC"
  VersionMajor 1 byte  0
  VersionMinor 1 byte  1
  VersionBuild 1 byte  0
  Flags        1 byte  0

Section:
  SectionId    u8
  PayloadSize  i32 little-endian
  Payload      byte[PayloadSize]
```

| SectionId | Name | C# 0.1 profile payload |
| --- | --- | --- |
| `0x01` | TYPE | Per-function type metadata. Typed functions store parameter types, all local-slot types, and an optional return type. Legacy FunctionInfo records store only parameter/local counts. |
| `0x02` | CONSTANT | Constant sequence. The current codec stores `int`, IEEE 754 binary32 `float` (4 bytes), `bool`, `decimal`, and UTF-8 `string` constants. Decimal payloads are four little-endian signed 32-bit words matching the C# decimal bit representation. |
| `0x03` | FUNCTION | Stores EntryPointIndex, function name, and EntryIp in the instruction array. |
| `0x04` | CODE | Stores instruction count and each instruction as `opcode:u16 + operand0:i32 + operand1:i32`. |
| `0x80-0xFF` | Custom / Extension | Unknown sections in this range may be skipped using PayloadSize. |

- Unknown core sections in `0x01-0x7F` are load errors.
- Duplicate core sections, missing required sections, payload overruns, invalid UTF-8, and unknown opcode/value-kind values are load errors.
- The deserialized `Module` must pass the AloeVM verifier before execution.
- The current C# implementation stores `int` constants as signed 64-bit values to match `AloeValue`. The final language-level int width and canonical AloeBC representation will be re-frozen with the TypeId format.

### 6.3 Constant pool (overview)

- Manages string literals, numeric literals, type information, etc. in a centralized pool.
- Each entry is a variable-length record composed of “tag + length + body”.
- Example tags:
  - 0x01: UTF-8 string
  - 0x02: int32
  - 0x03: float32 (binary32)
  - 0x04: decimal

### 6.4 Type table

AloeBC uses a unified **TypeId** space for primitive, compound, and function types. Instructions and function signatures should refer to types through TypeId wherever practical.

- Every Aloe type (primitive / class / struct / enum / bitfield enum / `pipe<T>` / function type, etc.) is assigned a TypeId.
- `pipe<T>` is represented as a compound type containing the element TypeId, rather than as an unparameterized `PIPE` tag. Therefore `pipe<int>` and `pipe<string>` are distinct types.
- A function type stores its parameter TypeIds and an optional result TypeId; absence of a result represents `void`.
- enum / bitfield enum use an **int32 value representation** at runtime while retaining their Aloe type identity through TypeId.
- The number of valid bits for a bitfield enum (0–31) may be stored as metadata, for example to generate warnings.

> The Type Table is the canonical type table for the entire AloeBC module, not merely a function-signature table. This allows the verifier to validate `PIPE<T>`, locals, parameters, and results in one TypeId space.

### 6.5 Function table and code section

- Function table:
  - Function signatures (argument types, return type)
  - Number of local variables
  - Offset and length in the code section
  - Number of exception handler entries and offset to the first entry
- Code section:
  - Stores VM instruction sequences as a byte array.
  - See chapter 7 for details on the instruction set.

### 6.6 Exception handler table

Each function has an associated table of zero or more exception handler entries. Using the information in the function table, one can obtain the relative offset and number of entries from the beginning of that function’s code.

| Field name | Type | Contents |
| --- | --- | --- |
| TryStartOffset | uint32 | Offset (in bytes) from the beginning of the function’s code. Start position (inclusive) of the `try` block. |
| TryEndOffset | uint32 | End position (exclusive) of the `try` block. The range is interpreted as `[TryStartOffset, TryEndOffset)`. |
| HandlerStartOffset | uint32 | Start offset of the handler block (`catch` / `finally` / `filter`). |
| HandlerEndOffset | uint32 | End offset (exclusive) of the handler block. |
| HandlerKind | uint8 | Kind of handler. Example: 0 = catch, 1 = finally, 2 = filter (3+ reserved). |
| Reserved | uint8[3] | Padding and reserved for future use. Fixed to 0 in this version of the spec. |
| ExceptionTypeId | uint32 | Exception type ID (index into the type table) to be handled when `HandlerKind == catch`.<br>0 means “catch-all for any exception”.<br>For `finally` this is fixed to 0; for `filter` its behavior is reserved for future extension. |

- If there are multiple `catch` blocks for a single `try` region, multiple entries with the same `TryStartOffset` / `TryEndOffset` and `HandlerKind = catch` are listed.
- The order of evaluation of `catch` blocks follows the order in the table.
- A `finally` block may have 0 or 1 entry for each `try` region.

### 6.7 AloeBC verifier

AloeVM validates AloeBC before executing function code. Once code has passed validation, the VM does not need to re-check types, local indexes, function indexes, or branch depths for every instruction (implementations may retain defensive checks).

- Reject unknown opcodes and out-of-range constant, local, function, and TypeId references.
- Reject operand-stack underflow and type mismatches. `int32` and `bool` remain distinct validation types even if an implementation uses the same physical representation.
- Validate correct nesting of `BLOCK` / `LOOP` / `IF` / `ELSE` / `END`.
- Validate that `BR` / `BR_IF` depth refers to an active control frame.
- Structured blocks in v0.1 do not produce result values. At normal block termination and at a branch, the operand-stack height must match the target control frame's entry height.
- `CALL` pops parameter types and pushes the result type, if any, according to the callee function type.
- `pipe<T>` instructions validate the element type. Writing an int32 to `pipe<string>`, for example, is a validation error.
- Every reachable termination path of a non-`void` function must return a value of the declared result type.

After an unconditional `BR` or `RET`, the verifier may use a WebAssembly-like polymorphic stack for unreachable code. Structural validation of opcodes, indexes, and control nesting continues even in unreachable regions.

### 6.8 Validation errors and runtime traps

- **Validation error**: type mismatch, stack underflow, invalid index, invalid branch depth, malformed control nesting, and similar structural errors. The module is rejected before execution.
- **Runtime trap / exception**: division by zero, writing to a closed pipe, an invalid read from an empty pipe, host runtime failure, and similar state-dependent failures.

<a id="vm-ch7"></a>

## 7. Instruction set and WASM mapping (overview)

### 7.1 Instruction categories

The instruction set is roughly divided into the following categories, with each category assigned a 1-byte category ID.

- Stack operations
  - PUSH, POP, DUP, SWAP, etc.
- Arithmetic / logical operations
  - ADD, SUB, MUL, DIV, MOD
  - AND, OR, XOR, SHL, SHR
- Comparison operations
  - CMPEQ, CMPNE, CMPLT, CMPLE, CMPGT, CMPGE
- Control flow
  - BLOCK, LOOP, IF, ELSE, END, BR, BR_IF
- Function calls
  - CALL, RET
- Object operations
  - NEWOBJ, GETFIELD, SETFIELD, etc.
- Array / collection operations (future)
- pipe / filter / producer / consumer / connection / disconnection
- Exception handling / VM management / debugging instructions

> This specification defines only the policies for instruction categories and ID composition.\
> Concrete opcode values and bit layouts for each instruction are defined in a separate document, “AloeVM Instruction Set Reference”.

### 7.2 Instruction ID structure (category + index)

Each AloeVM instruction is assigned a **16-bit (2-byte) instruction ID**.\
The ID is composed of the upper 1 byte as the **category ID** and the lower 1 byte as the **index within the category**.

- 16-bit instruction ID structure:
  - Upper 8 bits: category ID (e.g., stack operations = 0x01, arithmetic = 0x02)
  - Lower 8 bits: index within that category (order in that category’s opcode table)
- In formula form, the instruction ID is computed as:

  ```
  OpcodeID = (Category << 8) | IndexInCategory
  ```
- Examples:
  - 1st instruction in the stack operation category (category ID `0x01`) → `0x0101`
  - 2nd instruction in the same category → `0x0102`
  - 3rd instruction in the arithmetic category (category ID `0x02`) → `0x0203`

| Category ID (upper 1 byte) | Category name (example) | Notes |
| --- | --- | --- |
| 0x01 | Stack operations | `PUSH`, `POP`, `DUP`, `SWAP`, etc. |
| 0x02 | Arithmetic operations | `ADD`, `SUB`, `MUL`, `DIV`, `MOD`, etc. |
| 0x03 | Logical / bitwise operations | `AND`, `OR`, `XOR`, `SHL`, `SHR`, etc. |
| 0x04 | Comparison operations | `CMPEQ`, `CMPNE`, `CMPLT`, `CMPLE`, `CMPGT`, `CMPGE` |
| 0x05 | Control flow | `BLOCK`, `LOOP`, `IF`, `ELSE`, `END`, `BR`, `BR_IF` |
| 0x06 | Call / return | `CALL`, `RET`, etc. |
| 0x07 | Memory access | load/store for locals / arguments / globals / fields, etc. |
| 0x08 | Object / array operations | `NEWOBJ`, `NEWARR`, `GETFIELD`, `SETFIELD`, etc. |
| 0x09 | Exception / error | `THROW`, `RETHROW`, `LEAVE`, etc. |
| 0x0A | pipe / filter / connection | Pipe creation / connection / disconnection / producer/consumer control, etc. |
| 0x0B | VM management / debugging | `NOP`, `HALT`, `BREAKPOINT`, etc. |
| 0xF0–0xFF | Implementation-specific / experimental | Reserved for extension instructions used only by specific implementations |

### 7.3 Location of detailed instruction set

Concrete opcode IDs, operand formats, and binary encodings for individual instructions are not defined in this document, but in a separate document: **“AloeVM Instruction Set Reference”**.\
Implementers should rely on the policies and category design described here, and consult the Instruction Set Reference for detailed definitions of the instruction set.

### 7.4 Structured control flow

AloeBC v0.1 uses WebAssembly-like **structured control flow** rather than arbitrary byte-offset jumps.

- `BLOCK` / `LOOP` / `IF` create control labels and are closed by `END`.
- `ELSE` corresponds to the nearest unfinished `IF`.
- `BR depth` / `BR_IF depth` use an unsigned nesting depth rather than a byte offset. The innermost active control label has depth 0.
- When the target of `BR 0` is a `LOOP`, control returns to the beginning of the loop; for a `BLOCK` or `IF`, control continues after its matching `END`.
- Arbitrary-address `JMP` / `JMP_IF_*` instructions are not part of the v0.1 core opcode set.

### 7.5 1:1 mapping policy to WASM

- `BLOCK`, `LOOP`, `IF`, `ELSE`, `END`, `BR`, and `BR_IF` map directly to their WASM counterparts.
- Basic arithmetic and comparison instructions are mapped as directly as possible to WASM instructions such as `i32.add` and `i32.lt_s`.
- Exception handling is represented using the WASM exception-handling extension, or a combination of error codes and structured blocks.
- pipe / filter are lowered through WASM `ref` types plus runtime / host functions.

### 7.6 Role of aloe2wasm

- In addition to the path “Aloe source → AloeBC → AloeVM execution”, there is a separate
  - Aloe source → intermediate IR → WASM, providing a **native WASM build** path.

  > <a id="wasm-scalar-subset"></a>Current direct WASM scalar prototype (2026-10-20): aloe2wasm supports synchronous free functions with typed Int, Float, Bool, Byte, Char, and enum parameters, locals, and returns. Int maps to i64, Float to IEEE 754 binary32 (WASM f32), and Bool/Byte/Char to i32; Char is a zero-extended UTF-16 code unit. Function-entry guards reject Int values outside signed-int32 bounds, Bool values other than 0/1, Byte values outside 0..255, and Char values outside 0..65535, preserving surrogate code units. The wider i64 storage used for Int does not widen its language-level domain. Numeric operations with at least one Float support Float/Int/Byte operands; arithmetic follows VM binary32 promotion, and comparisons preserve VM int32-vs-float ordering by widening to f64. Runtime guards trap non-finite results, multiplication/division underflow to zero from nonzero operands, division by zero, out-of-range numeric operands, and non-finite Float parameters. Float modulo uses binary32-preserving scaled subtraction, preserves dividend sign, traps for a non-finite dividend, a NaN divisor, or zero divisor, and returns a finite dividend for an infinite divisor. The no-argument tick(), GC.require(), and GC.finish() controls lower as no-ops because the engine reclaims strings and arrays; in a module with Tasks, tick() runs them ([the Task note](#wasm-tasks)). The GC.debug bool state is implemented as a private per-instance global initialized to false, preserved across calls and completed writes before a trap, and isolated between instances (decision 0027). The backend does not emit GC phase/timing logs or accept host debug settings. Scalar print uses explicit typed host imports under decision 0029; numeric conversions follow decision 0080 and strings/arrays decision 0081; other host imports and decimal operations are not lowered; class objects follow decision 0089 ([the class object note](#wasm-class-objects)). The AloeBC type checker keeps scalar kinds distinct despite shared physical WASM types.

  > <a id="wasm-scalar-print"></a>Scalar print imports (decision 0029): print(Int), print(Bool), print(Byte) and print(Char) call synchronous host functions aloe.print_int(i64), aloe.print_bool(i32), aloe.print_byte(i32) and aloe.print_char(i32), respectively; all return void. Only used kinds are imported, once per kind, in first-emitted-use order. Internal calls and exports include the function-import offset; export names remain unchanged. The host supplies the aloe object when instantiating the module. Each callback represents one output line and receives the original typed value (JavaScript BigInt for Int, Number for the other kinds; Bool is 0/1 and Char is one UTF-16 code unit). The host owns formatting and destination. print(Float) makes the VM's text inside the module (float.ToString with InvariantCulture: the shortest digits that round-trip, `-0` for negative zero, `d.dddE+XX` when the decimal point is more than 9 places left of or more than 3 places right of the first digit) and calls aloe.print_string; aloe.print_float(f32) is no longer imported (decision 0096). Missing/noncallable imports fail standard WASM instantiation. Callback exceptions propagate and retain prior completed GC.debug writes. Modules without scalar print remain import-free. String/object/array print and other host capabilities remain unsupported.

  > <a id="wasm-string-array-values"></a>Direct WASM strings and arrays (decision 0081): string and the fixed-length arrays int[], float[], bool[], byte[], char[], string[] and enum arrays work in locals, parameters and returns between functions inside the module. Supported operations are string literals, `+`, `==`/`!=` and `print`, and array literals, indexed reads and writes, `Length`, `foreach` and identity comparison, with the VM results. Out-of-range indexes trap. Values are WebAssembly GC references reclaimed by the engine, so such modules need an engine with WasmGC (Node.js 22, Chrome 119 or later); scalar-only modules do not. `print(string)` calls the host function `aloe.print_string(externref)`, and the host reads the text with the exported functions `aloe_string_length(ref): i32` and `aloe_string_char(ref, i32): i32` (UTF-16 code units). Functions with string or array parameters or returns are not exported. Since [decision 0104](../decisions/0104-wasm-arrays-in-object-and-boundary.md) (2026-12-22) they are: see [the boundary note](#wasm-boundary). Array literals are limited to 10000 elements. An .aloebc file made by a normal compilation carries no string/array type information; compile the source with aloe2wasm. Lists, Sets, Maps, nested, decimal, struct and object arrays were outside this decision; they work since decisions 0091 and 0097 (item 5).

  > <a id="wasm-class-objects"></a>Direct WASM class objects (decision 0089, part 13a, 2026-12-09): classes (with `extends`, virtual and override methods and traits), interfaces with method and getter-only property contracts, constructors, instance fields, public property getters, static fields, static properties and static methods, `is` and `as` between class and interface types, and `lock` work in direct WASM with the VM results. An object is a WasmGC record, the same `(array (mut anyref))` as an exception value (decision 0082): element 0 holds the class name and the fields follow; int and float fields are boxed, and bool, byte and char fields are i31 values. A virtual, interface or trait-view call goes through one generated function per call-site descriptor that compares the class name. Static fields are mutable anyref globals. A failed `as` raises InvalidCastException, and using an invalid reference (for example a reference field that was never assigned) raises InvalidReferenceException, with the VM's messages; uncaught, they trap. Reading a scalar or string field that was never assigned, an error in the VM, traps. Direct WASM runs one thread, so `lock` only checks that its target is valid (InvalidReferenceException "lock target is null or invalid.") and keeps no owner or re-entry count; the compile-time checks of `guarded`, `own` and `owners` apply as in the VM. Functions with object parameters or returns are not exported. Property setters, printing objects, and casts to arrays or maps are compile errors; Lists, Sets and Maps follow in part 13c-2; Tasks are described in [the Task note](#wasm-tasks), and structs, boxes and object arrays in [the value note](#wasm-values). Since [decision 0106](../decisions/0106-wasm-object-with-and-unimplemented-calls.md) (2026-12-22), `with` blocks work on objects and named boxes, and sources may call methods and properties of an interface or trait that no class implements: such a reference is always invalid, so the call throws `InvalidReferenceException` before its arguments are evaluated, as in the VM.

  > <a id="wasm-tasks"></a>Direct WASM Tasks (decision 0090, part 13b, 2026-12-11): Task construction, fields, `start()`, `stop()`, `delete`, method calls (which run at the call site), `tick()` and a Task deleting itself work in direct WASM with the VM results. A Task is a record like an object: element 0 holds the type name, then come its identity, state, active entry count, slot and type index, and then its fields. Each Task type keeps a slot table and a stack of free slots in globals, as the VM's Task pool does, so a new Task reuses the most recently freed slot of its type, identities start at 1 and only grow, and `print` of a Task shows `task#` and its identity. `tick()` takes a snapshot of the running Tasks in type declaration order and then slot order, and calls `run()` of each one that has not been deleted in the meantime; an exception from `run()` leaves `tick()`, and later ticks continue. A failed constructor deletes its Task. Using a deleted Task raises InvalidReferenceException with the VM's messages. A Task that deletes itself throws an internal exception that only `finally` blocks see; catch blocks, including untyped ones, do not catch it. A catch block inside such a `finally` can handle a new error, an error that escapes the `finally` reaches the caller of the Task entry, and otherwise that call returns normally. Functions with Task parameters are not exported. Since decision 0101 (2026-12-20) the host reads the VM's LastTaskFailure through two exports of every module that uses Tasks: `aloe_task_failure_id()` returns the identity (i64) of the Task whose `run()` failed last in `tick()`, or 0, and `aloe_task_failure_text(part)` returns a string reference for the Task type (0), the method (1), the exception type (2) or the message (3), or null; the host reads it with `aloe_string_length` and `aloe_string_char`. A later failure replaces the record, a later successful `tick()` keeps it, and it stays readable after a trap. As in the VM, Tasks run one after another. Decimal Task fields work since decision 0091 (part 13c-3), with the VM's results.

  > <a id="wasm-values"></a>Direct WASM structs, boxes and object arrays (decision 0091, part 13c-1, 2026-12-11): struct values (literals, constructors, fields, nested structs, properties, methods and `with`), boxing to `object` and the named boxes (Integer, Byte, Char, Float, String, Boolean), `as` to a primitive or a box with and without `ifnot`, implicit unboxing in operators, `unbox`, `invalid` and `delete` of a local, a reference field or an array element, and arrays of class, interface, `object` and named-box references work in direct WASM with the VM results. A struct value is a record like an exception value; writing a field makes a changed copy, as the VM does. A box is a record whose element 0 is the VM's box type name (for example `box:int`) and whose element 1 is the value; each boxing makes a new box, and `==` between references compares identity. A failed cast raises InvalidCastException and `unbox` of an invalid reference raises InvalidReferenceException, with the VM's messages. The invalid reference is a null reference. An array of references is a WasmGC `(array (mut anyref))` with the index checks of the other arrays. In direct WASM, `object` holds class objects and boxes; decimals since decision 0097 (item 5) and Lists, Sets and Maps since [decision 0100](../decisions/0100-wasm-collection-fields.md), and arrays since [decision 0104](../decisions/0104-wasm-arrays-in-object-and-boundary.md) (2026-12-22): an array stored in `object` is wrapped in a record whose element 0 is `array:` and its runtime name, so `print`, `is`, `as` and `ifnot` see its exact type and `==` compares the array itself, as in the VM. `Result<T>` follows with pipes (W16), decimal values and decimal boxes in part 13c-3 ([the decimal note](#wasm-decimal)), Lists, Sets and Maps in part 13c-2 ([the collections note](#wasm-collections)); arrays of structs work since decision 0097 (item 5).

  > <a id="wasm-collections"></a>Direct WASM Lists, Sets and Maps (decision 0091, part 13c-2, 2026-12-14): List, Set and Map locals, parameters and return values of int, float, bool, byte, char, enum, string and class, interface, object or named-box elements (Map keys and values alike) compile to direct WASM with the VM's results: literals (Set literals drop repeats keeping the first position; a repeated Map key keeps its first position and its last value), indexing, `Length` and `Count`, `List.Add` and `List.RemoveAt`, `Set` `Add`/`Remove`/`Contains`/`Clear`/`UnionWith`/`IntersectWith`/`ExceptWith`, `Map` indexing/`Set`/`Remove`/`ContainsKey`, aliases, and `foreach` in insertion order. A collection is one shared record (its runtime type name, an items record with spare capacity and a count); Sets and Maps search linearly, so the order is always the VM's. Out-of-range indexes (IndexOutOfRangeException), missing Map keys (KeyNotFoundException) and ints outside 32 bits (VmException) throw the same exceptions and messages as the VM. The compiler records each collection's full type name in an optional AloeBC type-name section (0x06) that is written only for direct WASM modules with collections, so other modules are unchanged. Since [decision 0100](../decisions/0100-wasm-collection-fields.md) (2026-12-20), Lists, Sets and Maps also work in class instance fields and in `object`, with the VM's results: a field read names the collection type, the record is stored without a box, and print, is, as (with ifnot) and == treat it as in the VM (print shows the source type, such as int()). Struct fields cannot hold references in the language itself. Nested collections, such as int()() and int()[], work since decision 0097 (item 5), and printing a collection since decision 0097 (item 3).

  > <a id="wasm-decimal"></a>Direct WASM decimal (decision 0091, part 13c-3, 2026-12-14): decimal literals, locals, parameters, return values, class fields, `+ - * / %`, comparisons, mixing with int and byte operands, `print`, `to_int`/`to_byte`/`to_float`/`to_decimal`, and boxing to `object` and `Decimal` with `as`, `ifnot` and `unbox` give the results of .NET's System.Decimal, as the VM does. A decimal is an immutable WasmGC struct laid out like `decimal.GetBits` (96-bit mantissa, scale and sign); generated helpers compute each exact result with 32-bit limbs and round it like .NET (half to even, with the same division steps), and print gives the invariant text (a negative zero prints without a sign). Overflow, the multiplication and division underflow checks, division and modulo by zero, and the conversion range errors throw the VM's exceptions and messages. Only modules that use decimals get the decimal type and helpers, so other modules are unchanged. Decimals at the exported function boundary work since [decision 0104](../decisions/0104-wasm-arrays-in-object-and-boundary.md) ([the boundary note](#wasm-boundary)). Decimal arrays and decimal elements of Lists, Sets and Maps work since decision 0097 (item 5), and decimal exception fields with the VM's results; + concatenates only two strings in the language itself.

  > <a id="wasm-boundary"></a>Direct WASM exported function boundary ([decision 0104](../decisions/0104-wasm-arrays-in-object-and-boundary.md), 2026-12-22): functions whose parameters and return are scalars, strings, decimals or arrays of int, enum, float, bool, byte, char or string are exported; functions with other references (class objects, `object`, structs, Tasks, Lists, Sets, Maps, and arrays of decimals, structs, objects or arrays) are not. The host holds the strings, arrays and decimals as opaque values and makes and reads them with exports that a module has only when its signatures use those kinds: `aloe_string_new`, `aloe_string_set_char`, `aloe_string_length` and `aloe_string_char` (decision 0086); `aloe_array_length(array)`; `aloe_K_array_new(length)`, `aloe_K_array_get(array, index)` and `aloe_K_array_set(array, index, value)` for K = `int` (also enums, i64), `float` (f32), `bool`, `byte`, `char` (i32) and `string`; `aloe_decimal_new(lo, mid, hi, flags)` and `aloe_decimal_bits(decimal, part)` with the parts of `decimal.GetBits`. New arrays start with zeros, or empty strings; a set keeps the element in its range (a bool is 1 for any nonzero value, a byte keeps 8 bits and a char 16). A null argument, an index out of range, a part other than 0 to 3, or decimal flags with a scale above 28 or other bits set trap. `_start` stays scalar-only.

  > <a id="wasm-pipes"></a>Direct WASM pipes and filters (decision 0093, W16 part 1, 2026-12-14): `pipe<T>.create()` and `create(n)`, `write`, `close`, `foreach` over a pipe, user `filter`s and their binding and chaining (`|:`, `| filter(f) |`) give the VM's output and order. main and every filter are execution contexts with the VM's FIFO ready queue, wait queues and 1024-instruction quantum (each executed AloeBC instruction counts, a retried blocking operation counts again, synchronous property getters and static members count nothing and may not block). Pipe errors are catchable VmExceptions with the VM's messages; a deadlock rejects the run with the VM's message; an uncaught filter exception traps. Modules that use pipes need a JSPI host (Node 24+, Chrome 137+): the module imports `aloe.pipe_switch` (a `WebAssembly.Suspending` function) and `aloe.pipe_deadlock`, exports `aloe_pipe_context`, and `_start` is called through `WebAssembly.promising`; `AloeWasmCompiler.PipeSchedulerScript` is the glue. Standard filters (part 2): `tolower`, `toupper`, `ltrim`, `rtrim`, `trim`, `lineSplit`, `startswith`, `contains`, `strstr`, `join`, `camelcase`, `pascalcase`, `snakecase`, `quote_meta`, `urlencode`, `urldecode`, `htmlspecialchars`, `htmlspecialchars_decode`, `strip_tags`, `bin2hex`, `base64encode`, `base64decode` and `utf8` run one step per scheduler turn like the VM and give the VM's results; case mapping, white space and `Regex.Escape` use tables built from the compiling .NET runtime, so a VM on another .NET version may differ for newly added Unicode characters. Part 3 (2026-12-15): the condition, switch, while and map stages (decisions 0055, 0056 and 0077) are compiled to typed code once per bound stage; `pipe<Result<T>>`, `Result.Ok`/`Result.Err`, Result filters with failure pass-through and the failing filter and stage, and the VM's InvalidOperationException for `Value` of an Err or `Error` of an Ok work as in the VM; pipes of collections, structs and other values carry references; pipes may be used together with Tasks, and a pipe read or write that would block inside Task code (a `tick()` `run()`, a Task method or constructor) fails with the VM's "would block" VmException. Part 4 (2026-12-16): `html_entity_decode` (WebUtility.HtmlDecode, with the named-entity table of the compiler's .NET), `number_format` (decimal.ToString with the invariant culture: the standard formats C, E, F, G, N, P and R and custom formats; a spec .NET rejects fails each value), `csvenode`, `csvdecode`, `parse_str`, `json` and every `sort` (int, string, byte, bool, char, float and decimal elements, `desc`, and keyed struct sorts; stable like the VM) give the VM's results; an input the VM rejects fails the run in the VM and traps in direct WASM. Part 5 (2026-12-16): the hashes `sha256`, `sha1`, `md4` and `crc32` give the VM's digest bytes and read their input like the VM (sha1 and sha256 up to 4096 bytes a turn, crc32 every queued byte, md4 one byte a turn), so the order of output across contexts matches; `shuffle`, AES, zip and tar stay compile errors in direct WASM (decision 0093 item 3). Modules without pipes are unchanged.
- The closer AloeVM’s instruction set is to WASM’s, the simpler the compiler implementation becomes.
- Ideally, we aim for a level where “serializing AloeVM instruction sequences directly as WASM” is nearly possible.

<a id="vm-ch8"></a>

## 8. Object / lock / Tick execution model

The ownership unit for Mutable State is an **Object**, not a Task. Another Object obtains state through public properties and requests state changes through public methods. Every call runs at the call site (decision 0088).

> <a id="lock-model-status"></a>Decision 0083 (accepted 2026-12-05) replaced the Volatile State / CallBuffer / Tick Commit model of this chapter with lock-based synchronization. The migration is complete. Sections whose heading says "removed" or "replaced by decision 0088" remain only as a record; the other sections describe the current behavior. Migration steps: 3 lock / guarded / own / owners alongside the CallBuffer; 4 deferred reference counting, generation-numbered references, stack slot maps and safepoint checks; 5 removal of Volatile State / CallBuffer / Tick Commit / Quiescence; 6 direct WASM. Each step gets its own decision record. Host synchronous queries (8.15) stay.

> <a id="lock-step5b-vm"></a>Migration step 5b (decision 0088, implemented 2026-12-08): `async`, the Instance and Static CallBuffer, the async CallGraph, Tick Quiescence, the VMThread pool (`AloeVm.MaxVmThreads`) and the Task notification queue are removed. Every call runs at the call site; a Task notification runs at once even while the Task is stopped. `tick()` calls `run()` of each running Task once, in source order (Task type, then slot). Sections 8.4, 8.5 and 8.7–8.10, 8.13 and 8.16 remain only as a record of the removed model. Volatile / Committed State and the Tick Commit (8.3) were removed in step 5c.

> <a id="lock-step5c-vm"></a>Migration step 5c (decision 0088, implemented 2026-12-08): Volatile State, Committed State and the Tick Commit are removed. Each object-table entry and each static type keeps one field array; a field, element or reference-slot write is visible at once and replaces the old reference edge at once. A property query (InstancePropertyGet 11 and StaticMemberInvoke 76 with the query flag) reads the current state. Since decision 0124 it may also write, like a method: the checks that rejected writes during a property query were removed, statements about them in the notes of this specification describe earlier versions, and the last operand of StaticMemberInvoke is reserved (0). `tick()` runs the Task `run()` entries, then refreshes the runtime roots, frees unreachable objects and updates the Reference Graph; when `run()` throws, it rethrows without rolling back fields, static fields or Task fields. Sections 4.4 and 8.3 remain only as a record of the removed model. Bytecode, syscall numbers and the AloeBC container are unchanged.

### 8.1 Object ownership

- A class Object owns its member state. Other code changes it through the Object's methods and properties, or inside an `own` / `lock` block that may access it (language spec 19.17–19.19).
- Outside such a block, another Object does not directly read or write class member variables.
- A write is visible at once, during a Tick as well (decision 0088).

### 8.2 public property and state visibility

- A public property getter reads the current state of the target Object, whoever calls it (decision 0088).
- A getter follows the same rules as a method and may also write (decision 0124).
- An instance public property may have a setter for scalar types (decision 0047). It runs synchronously.

### 8.2.1 public static property

- A public static property belongs to a type's static context rather than to an Object instance.
- In `TypeName.Property`, TypeName is resolved as a type / static namespace rather than an Object Reference, so Object ownership rules do not apply.
- Both getter and setter may be defined. Assignment `TypeName.Property = value;` invokes the setter synchronously.

### 8.3 Volatile State (removed by decision 0088)

- Object-member writes update Volatile State directly during the Tick.
- An implementation may avoid copying the complete Object State and instead use Dirty Member + Volatile Value with lazy copy.
- The current C# reference-VM prototype stores Committed fields plus a dirty per-field Volatile overlay on each Object-table entry. Self/internal field reads in async methods prefer the dirty Volatile value, while an external `public property` query reads Committed State even during the same Tick.
- When an Object Reference field changes during a Tick, both the old Committed Reference and the new Volatile Reference remain strong edges until Tick Commit, aligning Query visibility with GC liveness.
- After the Instance CallBuffer reaches quiescence, `tick()` promotes dirty Volatile fields to Committed State, updates the Reference Graph, and only then returns to main.
- After Tick Commit, Volatile State is discarded or reset.
- **The TaskChangeBuffer / Change Record model for field-change history is removed.**

### 8.4 Instance CallBuffer (removed by decision 0088)

Decision 0065: the VM has a single CallBuffer. "Instance CallBuffer" (this section) and "Static CallBuffer" (8.7) describe its two ordering guarantees, per target Object and per type, not separate buffers.

- Each Object has a CallBuffer.
- The C# reference VM stores each public async instance-method invocation as a pending entry containing the target Object, function index, and arguments. Calls for one target Object run FIFO and never overlap; calls for different Objects may run on separate VMThread-pool workers. Calls enqueued during execution are included, and `tick()` waits until queues and workers reach quiescence.
- The target Object and Object Reference arguments of an unprocessed pending entry are protected from GC as Runtime Temporary Roots. This has the same liveness meaning as the future per-Object CallBuffer strong-reference metadata implementation.
- A public async method call from another Object is enqueued instead of being executed immediately.
- CallBuffer append is mutually exclusive and entries execute in recorded order.
- A CallBuffer entry holds its target Object and Object Reference arguments as Strong References until Call completion.

<a id="lock-step5a-vm"></a>**Migration step 5a (decision 0088, implemented 2026-12-08).** Synchronous public methods are entered at once, like the `CALL` instruction. A call that needs the runtime class (`virtual` methods and interface operations) uses `Syscall InstanceDispatchCall` (87): the compiler pushes the receiver, the arguments, the constant index of a descriptor string `Class=index;Class=@index` (`@` marks an `async` implementation) and the argument count. The VM looks up the runtime class of the receiver, then enters a synchronous implementation at once or enqueues an `async` one in the CallBuffer as before. The CallBuffer is removed in step 5b.

<a id="type-name-text"></a>**Type name text (decision 0097, 2026-12-18).** `Syscall TypeNameText` (90) pops a type name string and a reference or struct value and pushes the text `print` shows: `null` for an invalid reference, the given name when it is not empty, and otherwise the runtime type name of the heap object in source spelling (`box:int` becomes `int`). The compiler emits it before `Syscall Print`.

<a id="array-to-object"></a>**Array to object ([decision 0104](../decisions/0104-wasm-arrays-in-object-and-boundary.md), 2026-12-22).** `Syscall ArrayToObject` (91) pops a string, `array:` and the runtime name of an array, and leaves the array below it, which becomes an `object`. Only code compiled for direct WASM contains it: the compiler emits it where an array is stored in `object`, and direct WASM wraps the array in a record named by the string. The VM keeps the reference unchanged.

<a id="numeric-parse"></a>**From a string to a number ([decision 0120](../decisions/0120-standard-exceptions-and-parse.md)).** `Syscall IntegerParse` (92), `ByteParse` (93), `FloatParse` (94) and `DecimalParse` (95) pop a string and push the int, byte, float or decimal. The formats and exceptions are those of 2.4.2 in the language specification. A value that is not a string raises `VmException`.

<a id="array-new-fill"></a>**Making and filling arrays ([decision 0123](../decisions/0123-new-array-and-fill.md)).** `Syscall ArrayNew` (96) pops the runtime name of the array, the length and the first value of every element, in this order, and pushes the new array. The value of a reference element is null, an invalid reference. A length outside 0 to 16,777,216 raises `ArgumentException`. `Syscall ArrayFill` (97) pops a value and an array and sets every element to the value. An operand that is not an array and a value that does not fit the element type raise `VmException`.

<a id="function-values-vm"></a>**Function values (decision 0094, part 1, 2026-12-16).** A function value is a heap Object whose type name is `<function>`: field 0 holds the function index and the other fields hold the values the lambda captured. The compiler makes it with `ObjectAllocate` and `ObjectFieldSet`. `Syscall FunctionValueCall` (88) pops the argument count, the arguments and the function value, then calls the function with the captured values followed by the arguments, like the `CALL` instruction. An invalid function value raises VmException; so do a wrong argument count and an Object that is not a function value. A lambda is an ordinary function whose first parameters are its captures. The GC follows the fields like any Object. Part 2 (guarded function types): a guarded lambda is an Object of type `<guarded-function>` and a function whose parameter 0 is `this`. `Syscall FunctionValueCallWithOwner` (89) pops the argument count, the arguments, the function value and the owner; a guarded function value receives the owner first, then its captures and the arguments; a `<function>` value ignores the owner. Calling a guarded function value with `FunctionValueCall` raises VmException. Part 3 (direct WASM, 2026-12-17): for direct WASM only, operand 1 of both syscalls is 1 plus the constant index of the call signature (for example `Int,String->Bool`); the VM ignores it.

### 8.5 CallBuffer ordering and determinism (removed by decision 0088)

- CallBuffer locking establishes a call order for one execution and avoids data races.
- If multiple VMThreads compete for the lock simultaneously, OS scheduling may change lock-acquisition order.
- The C# reference VM synchronizes CallBuffer and Heap operations and serializes calls with the same target Object. Code that concurrently accesses another shared Object through references still needs an ownership discipline; the prototype does not enforce transitive Object ownership. Scheduling across different Objects is not deterministic.
- Sender Object ID / Sender Sequence / Logical Call Order or similar rules for complete determinism are future work.

### 8.6 self calls and synchronous processing

- A self call where `targetObject == currentObject` executes synchronously, like every other method call.
- Private / protected instance methods execute synchronously and may return values.
- Ordinary functions and ordinary static methods execute synchronously and may return values.

### 8.7 Static CallBuffer (removed by decision 0088)

- A public static async method uses a Static CallBuffer owned by its class / type.
- Static async calls are also processed before the current Tick ends, including calls enqueued while draining.
- The C# reference VM processes each type's queue FIFO and runs at most one Static CallBuffer call for a type at a time. Calls for different types may run in parallel. Calls enqueued while a type is running are processed in the same Tick.

### 8.8 async CallGraph (removed by decision 0088)

- Public async instance methods and public static async methods participate in CallGraph analysis.
- An async-to-async call adds an edge, and every cycle including a self cycle is a Compile Error.
- Dynamic dispatch contributes every statically reachable target; validation may be repeated at final link time.
- SCC or an equivalent algorithm may be used for cycle detection.

### 8.9 Calls generated during a Tick (removed by decision 0088)

- Calls present at Tick start and new async Calls enqueued while processing the Tick are all executed in the same Tick.
- Ordinary CallBuffer entries are not carried into the next Tick.

### 8.10 Tick Quiescence (removed by decision 0088)

```
Running async method count == 0
AND
all Instance CallBuffers == empty
AND
all Static CallBuffers == empty
AND
Scheduler pending work == 0
```

The state above is Tick Quiescence. If a new Call is added, Quiescence has not been reached.

### 8.11 main() and tick()

- `main()` is the one-time Root Scope / Tick Driver.
- The set of Object References reachable directly or indirectly from main scope is the semantic Root.
- `tick()` is callable only from main and may be implemented as a Runtime intrinsic or dedicated statement.
- `tick()` is synchronous. When it returns, `run()` of each running Task has been called once, unreachable Objects have been freed (4.11), and the Reference Graph / Reference Group / Reference Count updates have completed. Moving Objects and releasing Banks (Plan / Sweep / Move / FreeBlock) are separated from `tick()`.
- When main returns, the program terminates and the remaining Object Graph / Reference Groups may be destroyed.

### 8.11.1 Embedding host (decision 0085)

- `AloeExternRegistry` holds the host implementations of extern static methods by qualified name (.NET delegates; int maps to long or int, float to double or float, enum to a .NET enum, long or int).
- `new AloeVm(module, settings, externs)` checks the module when the VM is created: every extern method the program calls must be registered with a matching signature, or a `VmException` lists them all. Syscall 86 `HostCall` (operands: the name and signature string constants) calls the implementation with the frame's arguments; the AloeBC container and existing opcodes are unchanged.
- `AloeHost.Load(module, settings, externs)` creates the VM and runs `main` once as initialization (`InitResult`). `host.Call("update", AloeValue.FromFloat(dt))` then calls a top-level function or a public static synchronous method by name and returns its result. The heap, objects and static state stay between calls. `Call` does not run `tick()`; a called function cannot run it either, because `tick()` is callable only from `main`. An Aloe exception that escapes becomes `AloeScriptException` (TypeName, ScriptMessage) and the VM stays usable. Calls on one host must not overlap; an overlapping call is an error.

### 8.12 VM Tick pipeline

```
tick()
  ↓
run() of each running Task, in source order (decision 0088)
  ↓
Runtime Temporary Reference refresh
  ↓
Release of unreachable Objects / Reference Groups
  ↓
Reference Graph / Reference Group update
  ↓
tick() return
```

### 8.12.1 Explicit GC Runtime intrinsics

- `GC.debug` is a runtime-provided read/write `public static property<bool>` that may be read or changed from main. While true, the runtime emits GC diagnostics for Reference Graph / Plan / Sweep / Move / FreeBlock processing; false disables them. It is independent of VM instruction tracing and does not change liveness or GC budgets.
- Where measurable, a GC work completion log includes `elapsedMs`, `heapUsedBytes`, and `heapReservedBytes`. The C# reference VM also reports `managedBytes` from `System.GC.GetTotalMemory(false)` as a host-memory reference value.
- `heapUsedBytes` is the total byte size of fixed Aloe Heap slots occupied by live Objects; `heapReservedBytes` is the total capacity of all currently allocated Banks.
- If GC debug became true at least once during a program run, the C# reference VM emits `[PERF] Program end` when execution completes. Program `elapsedMs` covers entry-point execution only and excludes compilation; `gcElapsedMs` is cumulative GC work time during the same run.
- For Host managed-heap diagnosis, the `[PERF]` summary may report `managedStartBytes` / `managedBytes` / `managedDeltaBytes`, the Host managed allocation delta `allocatedDeltaBytes` for the same program run, and .NET GC collection-count deltas `hostGcGen0` / `hostGcGen1` / `hostGcGen2`. These are Host diagnostics independent of Aloe Heap liveness, and diagnostics must not force a Host GC collection.
- A REPL implementation may route GC diagnostic output to the current REPL session output.
- `GC.require()` is a Runtime intrinsic callable only from main. The VM refreshes Runtime Temporary References from the current stack / frame locals and advances one Plan / Sweep / Move / FreeBlock unit within the normal GC budget.
- If `GC.require()` does not complete the Plan, the active Plan may continue in later GC work.
- `GC.finish()` is a blocking Runtime intrinsic callable only from main. If an active GC Plan exists, it runs synchronously until that currently requested GC cycle reaches PlanCompleted. If no active GC Plan exists, it is a no-op and must not start a new Plan or GC cycle.
- `GC.finish()` does not change Object / Reference Group liveness rules. To guarantee completion, an implementation may temporarily relax the normal moved-object / moved-byte budget only while this explicit operation is active.
- The VM may initiate automatic GC equivalent to `GC.require()` at safe execution points in response to memory pressure or similar policy. The explicit API does not disable normal automatic reclamation.

### 8.13 VMThread Pool and scheduling (removed by decision 0088)

- The C# reference VM uses isolated operand and call stacks per worker. `AloeVm.MaxVmThreads` bounds concurrent workers and defaults to the processor count.
- At most one instance CallBuffer worker runs for a target Object, and at most one Static CallBuffer worker runs for a type. Different Objects and different types may run in parallel.
- Heap operations are synchronized. This protects Heap structures and individual field operations; it does not provide a transaction across multiple Objects or enforce ownership of Objects reachable through arguments.
- Host syscall callbacks are serialized per VM. Pipe state changes are synchronized; a blocking pipe operation from a VMThread-pool worker fails with a VM error rather than suspending.
- GC cannot run while `tick()` is draining worker queues. `tick()` waits for active workers and newly enqueued calls before committing Volatile State.
- The synchronous Browser host drains CallBuffers inline on the current thread without blocking monitor waits. Calls remain deferred until tick(), per-object/type FIFO and final commit semantics are preserved, and newly enqueued calls drain before return. MaxVmThreads does not create parallel Browser workers.

### 8.14 Separation from Game Frames

- A VM Tick is not the same concept as a Game Render Frame.
- The VM does not know Renderer / VSYNC / Frame Clear / GPU concepts.
- A Host Runtime may use a flow such as Input processing → Aloe commands → tick() → Physics → Render.

### 8.15 Host synchronous Queries

- Static methods such as Keyboard.isDown / isPressed may synchronously query Host state.
- The C# reference VM serializes registered Host syscall callbacks. Other Host state accessed outside that callback path remains the Host's responsibility.

### 8.16 async failure and Tick atomicity (replaced by decision 0088)

**Step 5b (2026-12-08).** The three `on error` forms and `CallBuffer.onError` are removed. An exception propagates to the caller of the method, as in C#. An exception that escapes a Task's `run()` fails the `tick()`: the VM records the failure in `LastTaskFailure`, throws it from `tick()` and accepts the next `tick()`. Host side effects are not rolled back. Syscall 67 CallBufferSetErrorHandler is removed and its number stays reserved; 68 ExceptionTypeTest, 69 ExceptionCast and 70 ErrorHandlerRethrow stay (filter `on error` and catch use them). The text below records the earlier model.

Decision 0065 (implemented 2026-11-29). An exception that escapes a public async instance method, a public static async method or a Task notification is escalated in three steps: (1) the first matching `on error` handler of the target's class (derived class before base class), of its type for `static on error`, or of the Task declaration; it runs in the target's serial context, and for a Task as a Task entry with `this` as the Task; (2) the free function set by `CallBuffer.onError`; (3) whole-Tick failure. A step that completes normally handles the failure, the failed call's completed changes remain and the Tick continues. `throw;` passes the same exception to the next step and a new exception replaces it. `CallBuffer.onError` calls are serialized inside the VM even when failures happen on parallel workers. Setting `CallBuffer.onError` while `tick()` is processing the CallBuffer is a VM error that fails the Tick.

On whole-Tick failure the scheduler joins workers already running, discards calls and notifications that have not started or were queued during the Tick, discards all Volatile State and the Task field changes of that Tick, and throws the first recorded exception from `tick()`; when several failures were recorded its message includes the count. The VM then accepts the next `tick()`. New Objects created in the failed Tick are not removed, and Host side effects that completed before the failure are not rolled back (H12). Handler tables are stored in a module constant; syscalls 67 CallBufferSetErrorHandler, 68 ExceptionTypeTest, 69 ExceptionCast and 70 ErrorHandlerRethrow are appended, and opcodes, existing syscall numbers and the AloeBC container are unchanged.

<a id="lock-execution"></a>

### 8.17 lock execution (decision 0083)

- `lock(x)` gives mutual exclusion per object, with the same meaning as in C#. The VM keeps only the lock bookkeeping: owner context and re-entry count. It is created the first time the object is locked.
- Re-entry from the same context increments the count and does not wait.
- Leaving a lock block, including by an exception, releases one level. Writes are not undone.
- `guarded`, `own` and `owners` are compile-time rules (language spec 19.17–19.19). The VM does not check them at run time and does nothing for an own block.
- Reads and writes without a lock access the current value. Values of 64 bits or less and references are not torn; `decimal` and struct values may be torn (as in C#).
- Method calls execute immediately on the caller's stack. There is no queued call.

> <a id="lock-step3a-vm"></a>Implementation status (decision 0084, step 3a, 2026-12-06): syscalls `LockEnter` (84) and `LockExit` (85) take the target reference from the stack. The owner is the OS thread together with the scheduler context; re-entry by the same owner increments the count, another VMThread waits, and a different context on the same OS thread is a VM error instead of a deadlock. Each call frame records the locks it holds; an exception releases the locks of every frame it unwinds and, in the catching frame, the locks taken after its handler was installed. The compiler emits `LockExit` on normal exits and before `return` / `break` / `continue`.

<a id="lock-tasks-safepoints"></a>

### 8.18 Tasks and safepoints

- A started Task stays running across Ticks: each `tick()` calls its `run()` once until it is stopped or deleted (decision 0088).
- `tick()` is a safepoint. It frees objects that are no longer needed (4.11). Since migration step 4 (decision 0087) the end of `tick()`, after the Task `run()` entries finish, frees unreachable objects. Step 5c (decision 0088) removed the Volatile commit.
- `GC.require()` is also a safepoint. It frees objects and, within its budget, moves objects and releases Banks as in 8.12.1; `GC.finish()` completes that work.
- The compiler inserts no safepoint checks at loop heads or function calls. They are not needed while no code runs across Ticks on another thread.
- A parallel `map` does not lock elements automatically.

<a id="lock-removed"></a>

### 8.19 Removed in migration step 5

- Volatile State and Committed State (8.1–8.3), the Instance and Static CallBuffer (8.4, 8.5, 8.7), the async CallGraph (8.8), calls generated during a Tick and Tick Quiescence (8.9, 8.10), and the Tick pipeline steps for Volatile commit (8.12).
- Step 5b (2026-12-08) removed the CallBuffer, the async CallGraph, Tick Quiescence, the VMThread pool and the Task notification queue (8.4–8.10, 8.13), and the `on error` forms (8.16). Syscalls 10 InstanceAsyncEnqueue, 19 StaticAsyncEnqueue, 20 InstanceVirtualAsyncEnqueue and 67 CallBufferSetErrorHandler are removed; their numbers stay reserved.
- Step 5c (2026-12-08) removed Volatile State, Committed State and the Tick Commit (8.1–8.3, 8.12). No syscall or opcode changed.

<a id="lock-direct-wasm"></a>

### 8.20 Direct WASM under the lock model

- Direct WASM uses the same compile-time checks.
- Direct WASM runs one thread, so lock only checks that its target is valid; it keeps no owner or re-entry count (decision 0089, refining the re-entry count planned here). Memory safety is left to WasmGC.

<a id="lock-vm-open"></a>

### 8.21 Open issues

1. How `GC.require()` / `GC.finish()` (8.12.1) relate to safepoints: decided by decision 0087 (8.18). `tick()` frees without moving; `GC.require()` frees and moves within its budget; `GC.finish()` completes the work.
2. Task notifications and `on error` without the CallBuffer: decided by decision 0088. A notification runs at the call site; every `on error` form except the filter one is removed.

<a id="vm-ch9"></a>

## 9. Open issues / TODO

### 9.1 Undecided items

1. Resolved by decision 0124: a property getter follows the same rules as a method.
2. How shared state behind mutable globals / static fields and settable public static properties is synchronized if code runs on several threads in the future.
3. Resolved by decision 0083: an Object shared through a reference is protected with `lock`.
4. Resolved by decision 0088: a constructor calls other Objects at the call site, so `this` does not escape asynchronously.
5. Resolved by decisions 0065, 0067 and 0088: Tick failure does not roll back Host side effects; an exception propagates to the caller, and one that escapes a Task's `run()` fails the `tick()` (8.16).
6. Resolved by decision 0088: there is no Static CallBuffer.
7. Resolved by decision 0124: the order inside a `tick()` is fixed by decisions 0088 and 0090; recording and replaying input is outside the scope of 1.0.
8. Resolved by decision 0088: writes are visible at once, so there is no one-Tick latency.
9. Graph-edge rules for Object Reference properties and Object References stored in Collections.
10. Reference Group merge / split / Dirty local SCC update algorithms.
11. Resolved by decision 0090: a Task created during a `tick()` runs from the next one.
12. Resolved by decision 0067: Host side effects are neither delayed nor rolled back.
13. Intra-Tick visibility of Pipe data.

### 9.2 Future extension candidates

- JIT compilation layer (native code for hot functions).
- Debugger hooks (breakpoints, step execution, variable watch).
- Profiler API (measuring execution time and allocated memory).
- Distributed execution (pipes across multiple processes/nodes).

> Even with the current contents of this specification, the goal is to make it possible to implement **an Aloe compiler, the C# AloeVM implementation, and an `aloe2wasm` prototype**.\
> However, details of the instruction set and memory management are expected to be refined through experimentation.

---

<a id="editor-notes"></a>

## Appendix: Editing policy for generative AI (not part of the specification body)

This appendix describes the rules for editing the AloeVM specification using a generative AI system (e.g., ChatGPT). It is **not** part of the main specification text, and it must never override the technical content of the specification.

- Do not change the technical meaning or behavior of the specification. Fixing typos or unifying obvious notation inconsistencies is allowed, but algorithms or behavioral semantics must not be changed.
- Do not change chapter structure or heading order unless explicitly instructed by the user.
- Keep the logic of existing sample code or pseudo code; do not perform cosmetic changes such as arbitrary casing modifications that do not improve clarity.
- Content explicitly stated to be “defined in another document” (e.g., instruction set details) must not be inlined into this specification. When more detail is needed, add only references such as “See the AloeVM Instruction Set Reference”.
- When updating metadata, always update `edit-version` and `edit-date` in the header.
- **Handling of timestamps:**
  - `edit-date` must always use the **current time in the Asia/Tokyo time zone**.
  - The format must be ISO 8601 (e.g., `2025-12-03T11:45:54+09:00`) and include date, time, and timezone offset.
  - Do not guess or use a different timezone; generative AI must write the exact current time in Asia/Tokyo as provided by the user or by a dedicated tool.
- This appendix itself may be extended or corrected when needed, but such changes must not affect the technical contents of the main specification.

> <a id="reference-cast-runtime"></a>Reference-cast runtime prototype (2026-10-13): Syscall 25 ObjectCast pops a String descriptor then a value, returning the original live Object reference or throwing InvalidCastException for incompatible kinds, Null, dead handles or runtime types. Syscall 26 ObjectTryCast takes the same inputs and pushes the reference (Null on failure), then a Bool success flag. Malformed descriptors raise VmException in either call. Descriptor object accepts any live heap Object; class:Base|Derived uses unique identifier names and exact runtime TypeName membership; array:int[] and other supported array descriptors require exact runtime names, including nominal leaf names and rank. Class target lists reuse the compiler closed allowlist and do not add independent inheritance/authenticity metadata. Checks do not allocate, mutate the heap, copy objects or consume references. The compiler branches on the try flag for lazy ifnot fallback and validates that fallback with ObjectCast. Getter-query checks are read-only; reference roots and subsequent state reads use existing VM rules. Scalar conversion remains unsupported; direct WASM support was added later ([decision 0089](#wasm-class-objects)); boxing/nonconsuming extraction are described below. See [the reference-cast decision](../decisions/0003-checked-reference-casts.md).

> <a id="primitive-cast-runtime"></a>Primitive identity-cast runtime prototype (2026-10-13): Syscall 27 PrimitiveCast and 28 PrimitiveTryCast pop a String descriptor then a value. Canonical descriptors are int, byte, char, float, decimal, string and bool (source boolean is normalized to bool). Exact value-kind matching is required; int also requires signed-int32 range and float finite binary32. Cast returns the original value or raises InvalidCastException; TryCast pushes value/Null then Bool success. Malformed or non-String descriptors raise VmException. Scalar identity checks do not convert or parse; matching box extraction and boxing are described below. Compiler branches implement lazy ifnot and recheck the fallback. Source enum/struct/pipe guards preserve nominal boundaries; arbitrary bytecode Int values have no enum tag. Direct WASM support was added later ([decision 0091](#wasm-values)). See [the primitive-cast decision](../decisions/0004-primitive-identity-casts.md).

> <a id="boxing-runtime"></a>Primitive boxing runtime prototype (2026-10-13): Syscall29 PrimitiveBox pops a valid primitive, allocates a fresh one-field box:\<canonical-name> heap object, initializes its payload and pushes its handle under the existing heap lock. Supported names are int/byte/char/float/decimal/string/bool; int32 and finite-float domain checks precede allocation and invalid raw inputs raise VmException. Syscalls27/28 additionally extract a live matching one-field box payload before exact-kind/domain validation. They do not consume the handle. Dead, uninitialized, wrong-shape/kind or corrupt payloads fail InvalidCastException or Null/false for try. Extraction reads the current state; no source box writes are exposed. Raw hosts can modify heap fields and are responsible for descriptors/shape/payload; source enum identity is not recoverable from arbitrary Int bytecode. Existing roots and counted heap edges retain boxes; primitive/String payloads add no outgoing Object edges. No codec or opcode change; direct WASM support was added later ([decision 0091](#wasm-values)); named box APIs are described below. See [the boxing decision](../decisions/0005-primitive-boxing.md).

> <a id="named-box-runtime"></a>Named box runtime prototype (2026-10-13): ObjectCast/ObjectTryCast additionally accept canonical box:int/byte/char/float/decimal/string/bool targets, checking a live exact descriptor, one-field layout and exact primitive payload/domain. Invalid descriptors raise VmException; incompatible/dead/corrupt boxes raise InvalidCastException or return Null/false for try. Source named constructors/ToXxx reuse existing PrimitiveBox/PrimitiveCast and reference casts, preserving layout and IDs. Box leaf array descriptors box:int[] etc validate the same live box payload and nested ranks match exactly. Existing reference edges/roots apply; no new opcode, syscall ID, codec format or source payload mutation API. Raw callers remain responsible for descriptor/shape/payload consistency. See [the named-box decision](../decisions/0006-named-box-types.md).

> <a id="local-reference-runtime"></a>Local-reference validity runtime prototype (2026-10-13): Syscall30 PrimitiveUnbox pops a canonical primitive String descriptor then a reference, requires a live Object, validates the matching box payload and pushes the primitive. Invalid references raise InvalidReferenceException, incompatible/corrupt boxes InvalidCastException and malformed descriptors VmException. It does not mutate locals/heap itself; compiler-generated invalid-marker/store instructions clear the source local only after success. Syscall31 ReferenceRequireLive takes and preserves a live heap handle or throws InvalidReferenceException. Syscall32 ReferenceInvalid pushes existing AloeValue.Null as the source invalid marker, preserving the AloeBC constant format (Null constants remain unsupported). Existing StoreLocal and comparison rules implement idempotent delete and ==/!= invalid checks. Existing roots/strong edges/GC remain; raw callers must not confuse marker generation with a source assignment permission. Older VMs cannot execute these new syscall IDs. See [the local-validity decision](../decisions/0007-local-reference-validity.md).

> <a id="reference-slot-runtime"></a>Reference-slot runtime prototype (2026-10-13): Syscall33 ReferenceArrayInvalidate and34 ReferenceFieldInvalidate pop index then owner, require a live owner/in-range reference slot, and clear the slot using the existing heap setters. Syscall35 ReferenceFieldGet reads Object-or-Null reference fields from the current state, leaving primitive raw field-read contracts unchanged. Reference-array ArrayGet permits an invalid Null marker while ArrayCreate/ArraySet continue rejecting Null reference elements. Compiler captures/root-retains owner/index, extracts using Syscall30 and invokes clear only after success; delete omits the element read. The old reference edge is removed at once (decision 0088). No physical destruction, new GC algorithm, value kind or codec/opcode layout is added; older VMs cannot execute new IDs33/34/35. Raw field helpers trust supplied field/value consistency because no independent field type table is introduced. See [the reference-slot decision](../decisions/0008-reference-slot-consumption.md).

> <a id="list-mutation-runtime"></a>Resizable List runtime (2026-10-14): Syscall36 ListAdd pops value then List handle, validates the exact element kind, and appends to the same List ObjectId. Syscall37 ListRemoveAt pops int index then handle, requires an existing index, removes that element and shifts later values left. Aliases keep the same runtime object and observe Length/element changes. Changes are visible at once, also to property getters (decision 0088). Old and new reference edges remain until commit, which discards the old edges. Since decision 0124 both syscalls may also run in property getters. Heap field capacity may be relocated while preserving stable ObjectId. Opcode/AloeBC encoding is unchanged; older runtimes do not recognize Syscalls36/37. See [the design decision](../decisions/0014-resizable-list-operations.md).

> <a id="set-runtime"></a>Basic Set runtime (2026-10-14): descriptors use set:\<element-array-descriptor>. ArrayCreate validates elements and removes equal duplicates while preserving first insertion order. Syscall38 SetAdd and 39 SetRemove pop value then a live Set handle, validate the exact descriptor element type, and resize the same object; adding an existing value and removing a missing value are no-ops. Syscall40 SetContains pops value then handle and pushes Bool, reading the current fields. Syscall48 SetClear pops a live Set handle, removes every element, and preserves the Set ObjectId; clearing an empty Set is a no-op. Syscalls49-51 SetUnionWith, SetIntersectWith and SetExceptWith pop source then destination handles, require exact matching Set descriptors, and mutate the destination while preserving its ObjectId and insertion order (union appends only new source values). Self-operations are safe. ArrayLength returns Set Count and ArrayGet supports foreach iteration; ArraySet rejects Set handles. Mutation preserves ObjectId, aliases and heap edges, is visible at once (decision 0088) and may also run in property getters (decision 0124). Source supports primitive scalars, strings, enums and statically named class references, with class references compared by ObjectId identity; structs, generic object references and other references remain unsupported. No opcode/AloeBC encoding changes; older VMs do not recognize Syscalls38-40 and 48-51. Direct WASM support was added later ([decision 0091](#wasm-collections)). See [the basic Set decision](../decisions/0015-basic-set-subset.md).

> <a id="map-runtime"></a>Basic Map runtime (2026-10-14): map:\<key-array-descriptor>|\<value-array-descriptor> stores key/value pairs in alternating heap fields. Class key and value descriptors may each contain internal | separators, so the Map delimiter is resolved by validating candidate key/value descriptors. Keys support primitive scalar, enum and class-array descriptors; values also support object[], class arrays and named-box arrays. Syscall41 MapCreate pops pair count, descriptor, then key/value pairs in reverse, validates both descriptors and values, and pushes a live Map handle. Duplicate keys keep their first position and last value. Syscall42 MapGet pops key then handle and pushes the associated value or raises KeyNotFoundException. Syscall43 MapSet pops value, key and handle and inserts/replaces. Syscall44 MapRemove pops key and handle; a missing key is a no-op. Syscall45 MapContainsKey pops key and handle and pushes Bool. Syscall46 MapCount pops handle and pushes pair count. Syscall47 MapKeyAt pops int index then handle and pushes the key at that insertion-order position; it validates live handles, pair layout and index range and reads the current fields. Map reference values use the heap’s existing strong-reference accounting. Mutations preserve ObjectId/aliases and may also run in property getters (decision 0124). Exact Map descriptor casts are supported. Lookups are linear, with no hashing/performance guarantee. Older VMs do not recognize Syscalls41-47; opcode/AloeBC encoding is unchanged. Direct WASM support was added later ([decision 0091](#wasm-collections)). See [the basic Map decision](../decisions/0016-basic-map-subset.md).

> <a id="catch-exception-info-bindings"></a>Syscall52 CaughtExceptionInfo has no inputs and pushes ExceptionInfo with Message and TypeName string fields from the current frame's innermost caught ExceptionDispatchInfo. No active caught exception in that frame raises VmException; a caller's handler is not inherited. Snapshot edits do not change rethrow identity. No host callback, stack trace, opcode renumbering or AloeBC format change. Existing bytecode retains its behavior; new bytecode requires an updated VM. See decision0049.

> <a id="task-pool-foundation"></a>Pool-foundation milestone (superseded for scheduling by 8.12 and 8.18): Internal Task pool/root integration: Task instances use separate typed chunks and monotonically increasing identities, not ordinary heap Object allocations. Scalar-kind/domain checks and live ordinary Object-reference checks guard pooled fields; compiler-side nominal class binding is still pending. Deleting an inactive Task clears its fields and pushes the slot onto its type LIFO stack; active entries defer release until all entries exit. Deleted identities cannot operate on replacement slots. Retain duplicate ordinary Object roots, including deleted-but-active fields, until cleanup. Existing Object/Reference Group rules and physical GC scheduling remain unchanged. No executable source Task, Task notification dispatch, constructor callback, Scheduler, new wire value or syscall is introduced.

> <a id="task-scheduler-foundation"></a>Earlier implementation milestone (decision 0088 later removed the CallBuffer, the notification queue and the Volatile commit; see 8.12 and 8.18): Internal Task phase is sequential on the Tick caller, before existing Object CallBuffers drain to quiescence and Volatile commit/reference refresh. Pending/snapshotted/active notification Object arguments are strong roots; deletion releases queued arguments while retaining active entry arguments until cleanup. A Task entry failure stops dispatch, discards Task/Object queues, skips commit and rethrows the original failure at Tick; subsequent Tick remains faulted until runtime reset. LastTaskFailure exposes TaskId, TaskType, MethodName, ExceptionType and Message without publishing an exception object or stack trace. Preserving submissions retain queues/state; reset clears queues/failure/instances and retains bindings and identity monotonicity. Existing Object worker ordering, ownership, bytecode IDs and physical GC scheduling are unchanged. No per-Task OS thread, source Task bytecode, automatic rollback, Object pooling or CallBuffer batching is introduced.

> <a id="task-value-bridge"></a>Append EnumValueKind.Task=11 and syscalls TaskAllocate53, TaskFieldGet54, TaskFieldSet55, TaskStart56, TaskStop57, TaskDelete58 and TaskRequireLive59; prior IDs/opcodes stay fixed. TaskAllocate pops a registered type-name string and returns a Task identity, without running a constructor. Get pops index/Task and returns a value; Set pops value/index/Task. Lifecycle/live operations pop a Task; RequireLive pushes it unchanged. Delete accepts an invalid null marker/repeated deleted identity as a no-op and does not implement source self-delete unwinding. Kind/domain, field-index and live-identity checks precede pool access; operations use the existing VM gate. Task identities cannot be module constants or serialized constant payloads; kind11 local metadata and these new syscalls use the existing section layout. Older runtimes are not promised to accept them. Ordinary Object roots, Task scheduling, GC and physical collection timing retain their current contracts.

> <a id="task-bytecode-entries"></a>Earlier bytecode milestone: Optional core section0x05 stores ordered Task names, field-kind vectors, constructor index (-1 for absent), constructor kinds and named method function-index/parameter-kind bindings. Existing modules without Task definitions omit the section and retain their serialization. Load verification checks unique types/methods, required zero-argument run, reserved lifecycle names, supported scalar/Object signatures, function ranges/names/arity and typed implicit Task receivers/void returns. Add TaskConstruct60 (arguments, type name, count -> Task) and TaskInvoke61 (Task, arguments, method name, count -> void) without renumbering earlier IDs. Runtime entry bindings are module-specific; replacing a module with old or new Task metadata is explicitly deferred. Constructors and self calls run in isolated VM frame states, with parent roots retained and exception identity preserved through context restoration. Scheduler notifications/run keep the existing Tick-fault policy. Direct WASM rejected Task metadata at this stage; Tasks were added later ([decision 0090](#wasm-tasks)). No source Task emission or self-delete control unwind is enabled.

> <a id="task-source-subset"></a>Earlier implementation milestone: Initial Task source lowering is enabled: task declarations emit ordered module layouts and constructor/method bindings; new, scalar/ordinary Object fields, synchronous construction, local handle copies, start/stop, notifications and scheduler-only run use Task VM operations. Task handles remain distinct from Objects and cannot be passed to declared parameters/returns/fields/collections or boxed as Object; different Task types are not assignable. Direct this self calls and runtime-identical local aliases execute synchronously. Direct external Task/Object async calls in Task try/catch/finally are rejected; protected alias receivers without a proof of self identity are conservatively rejected (use this). Transitive effects are not checked. Replacing a module that has Tasks was added later, for new Task types only (decision 0125); self-delete control unwinding ([described below](#task-self-delete-unwind)) and direct WASM Tasks ([decision 0090](#wasm-tasks)) were added later; explicit delete this is a compile error and runtime self aliases are rejected before invalidation. This is an initial source subset, not complete Task-language acceptance.

> <a id="task-stable-self-alias"></a>Earlier implementation milestone: Task protected blocks now permit local aliases proven to retain self identity: an initializer must load this or another proven alias, and the binding must have no later assignment in the function. Typed locals, parentheses and alias chains are supported. Unproven or reassigned receivers remain rejected. This conservative lexical proof may reject safe code with later writes or same-name shadowing; runtime identity dispatch and Task lifetime rules are unchanged. Transitive effect checks and self-delete unwind remain deferred.

> <a id="task-cleanup-descriptor"></a>Earlier implementation milestone: Task modules distinguish generated finally cleanup from source catches using a sole TRY_CATCH entry with Operand1=-1. This requires Task metadata and an updated supporting runtime; other negative descriptors and mixed cleanup/catch tables are rejected. Source catch-all remains0, typed catches remain positive constant-index-plus-one. Modules without Tasks retain the existing finally encoding. Ordinary exception dispatch, return and nested finally behavior are preserved. This is preparation for self-delete unwinding; self-delete is still unsupported. No opcode IDs or section layout are changed.

> <a id="task-self-delete-unwind"></a>Task source delete now emits TaskDeleteAndUnwind62. Self deletion invalidates the handle immediately, bypasses user catches and visits tagged finally handlers through synchronous self entries. The Task body never resumes. Ordinary nested error handling inside cleanup is allowed; an escaping cleanup error overrides earlier failures and still visits outer cleanup before the Tick fails. An already uncaught error in a finally remains a failure when that finally deletes the Task; a handled user catch does not become a failure. Copied Object locals remain usable, and the active slot is withheld until all entries finish. Constructor self deletion returns a deleted Task handle after cleanup; a cleanup error instead fails new. Legacy TaskDelete58 retains its self-delete rejection before invalidation; recompile to opt into62 and cleanup descriptors. `ReplaceModule` accepts a module only if it has every Task type of the current module in the same form; living Tasks stay and call the functions of the new module ([decision 0125](../decisions/0125-wasm-and-repl-parity-fixes.md)); direct WASM support was added later ([decision 0090](#wasm-tasks)).

> <a id="task-entry-state-cache"></a>Task entry execution reuses at most16 private VM execution states. Value/call stacks, contexts, flags, identity and deletion state are cleared before return. Deletion/failure outcome is copied before recycling; active self-call parents keep separate leased states. Public CallFrame objects and local arrays are not reused. Stack capacity may be retained to reduce allocations. This is an internal execution-buffer optimization, separate from Object pooling; source semantics and bytecode are unchanged. Allocation/time comparisons require the separate benchmark report.
