[`< Back`](./)

---

# LLamaModelQuantizeParams

Namespace: LLama.Native

Quantizer parameters used in the native API

```csharp
public struct LLamaModelQuantizeParams
```

Inheritance [Object](https://learn.microsoft.com/en-us/dotnet/api/system.object) → [ValueType](https://learn.microsoft.com/en-us/dotnet/api/system.valuetype) → [LLamaModelQuantizeParams](./llama.native.llamamodelquantizeparams.md)

**Remarks:**

llama_model_quantize_params

## Fields

### **nthread**

number of threads to use for quantizing, if &lt;=0 will use std::thread::hardware_concurrency()

```csharp
public int nthread;
```

### **ftype**

quantize to this llama_ftype

```csharp
public LLamaFtype ftype;
```

### **output_tensor_type**

output tensor type

```csharp
public GGMLType output_tensor_type;
```

### **token_embedding_type**

token embeddings tensor type

```csharp
public GGMLType token_embedding_type;
```

### **imatrix**

pointer to importance matrix data

```csharp
public IntPtr imatrix;
```

### **kv_overrides**

pointer to vector containing overrides

```csharp
public IntPtr kv_overrides;
```

### **tensor_types**

pointer to vector containing tensor types

```csharp
public IntPtr tensor_types;
```

### **prune_layers**

Pointer to vector containing layer indices to prune

```csharp
public IntPtr prune_layers;
```

### **max_buf_size**

Maximum bytes of tensor rows held in memory, 0 = native default (8 GiB).

```csharp
public UIntPtr max_buf_size;
```

### **activations**

Pointer to activations data.

```csharp
public IntPtr activations;
```

### **statistics**

Pointer to statistics data.

```csharp
public IntPtr statistics;
```

### **stats_schema**

Pointer to statistics schema names.

```csharp
public IntPtr stats_schema;
```

### **target_bpw**

Target bits per weight (bpw).

```csharp
public float target_bpw;
```

### **target_size**

Target file size in bytes.

```csharp
public long target_size;
```

### **state_file**

Pointer to bpw state file.

```csharp
public IntPtr state_file;
```

### **target_exclude**

Pointer to excluded GGML_TYPEs.

```csharp
public IntPtr target_exclude;
```

### **abort_callback**

Callback to abort quantization.

```csharp
public IntPtr abort_callback;
```

### **abort_callback_data**

Pointer to user data for abort_callback.

```csharp
public IntPtr abort_callback_data;
```

## Properties

### **allow_requantize**

allow quantizing non-f32/f16 tensors

```csharp
public bool allow_requantize { get; set; }
```

#### Property Value

[Boolean](https://learn.microsoft.com/en-us/dotnet/api/system.boolean)<br>

### **quantize_output_tensor**

quantize output.weight

```csharp
public bool quantize_output_tensor { get; set; }
```

#### Property Value

[Boolean](https://learn.microsoft.com/en-us/dotnet/api/system.boolean)<br>

### **only_copy**

only copy tensors - ftype, allow_requantize and quantize_output_tensor are ignored

```csharp
public bool only_copy { get; set; }
```

#### Property Value

[Boolean](https://learn.microsoft.com/en-us/dotnet/api/system.boolean)<br>

### **pure**

quantize all tensors to the default type

```csharp
public bool pure { get; set; }
```

#### Property Value

[Boolean](https://learn.microsoft.com/en-us/dotnet/api/system.boolean)<br>

### **keep_split**

quantize to the same number of shards

```csharp
public bool keep_split { get; set; }
```

#### Property Value

[Boolean](https://learn.microsoft.com/en-us/dotnet/api/system.boolean)<br>

### **dry_run**

calculate and show the final quantization size without performing quantization

```csharp
public bool dry_run { get; set; }
```

#### Property Value

[Boolean](https://learn.microsoft.com/en-us/dotnet/api/system.boolean)<br>

## Methods

### **Default()**

Create a LLamaModelQuantizeParams with default values

```csharp
public static LLamaModelQuantizeParams Default()
```

#### Returns

[LLamaModelQuantizeParams](./llama.native.llamamodelquantizeparams.md)<br>

---

[`< Back`](./)
