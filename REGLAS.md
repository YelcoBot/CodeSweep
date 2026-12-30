# CodeSweep — Reglas de limpieza

Reglas que hace CodeSweep, incluidas las que **no** hacen ni *Format Document* (`Ctrl+K, Ctrl+D`) ni *Code Cleanup* de VS (la mayoría vienen de CodeMaid).

**Estado:** ✅ hecho · ⚠️ parcial · ❌ pendiente
**Por defecto:** 🟢 activa · ⚪ apagada

## Cómo se configuran

- **Todas las reglas son parametrizables** en *Tools → Options → CodeSweep*: cada una tiene su casilla para activarla o apagarla, y algunas tienen parámetros (por ejemplo, el máximo de líneas en blanco).
- Las secciones de las opciones siguen la misma agrupación de este documento:
  - **A. Roslyn (C# y VB)**: limpieza de código.
  - **B. Universales**: cualquier archivo.
  - **C. Por lenguaje o tipo**: C# y VB, y markup.
  - **D. SQL (T-SQL)**: formato con ScriptDOM, en Visual Studio y en SSMS.
- Los grupos de **File Types** (C#, VB, Web Forms, Razor, HTML, XML/Config, XAML, Styles, Scripts, JSON, SQL) siguen decidiendo **qué archivos** entran al cleanup. Las reglas deciden **qué se hace** con ellos.
- **En SSMS** (22.7+) solo se limpia SQL: Tools → Options oculta los demás lenguajes. Las reglas universales (B) también aplican a los `.sql`.
- *(Opcional, más adelante)* las reglas de C#, VB y universales también en `.editorconfig` con claves `codesweep_*`, para fijarlas por repositorio. El formato SQL ya se puede fijar por repositorio con las claves de SSMS (ver D).

---

## A. Roslyn — C# y VB

Todas aplican **igual a C# y a VB**. Corren con Roslyn en segundo plano y en paralelo, sin abrir archivos.

| Regla | Por defecto | C# | VB | VS nativo |
|---|---|---|---|---|
| Formatear documento (respeta `.editorconfig`) | 🟢 | ✅ | ✅ | *Format Document* |
| Quitar `using` / `Imports` sin usar | 🟢 | ✅ | ✅ | *Code Cleanup* |
| Ordenar `using` / `Imports` (System primero) | 🟢 | ✅ | ✅ | *Code Cleanup* |
| Quitar variables locales sin usar | 🟢 | ✅ | ✅ | *Code Cleanup* (parcial, `IDE0059`) |

| Quitar código muerto dentro de métodos (ver A.2) | ⚪ | ✅ | ✅ | No (`CS0162` / `IDE0035` solo avisan) |

| Quitar métodos sin usar (ver A.1) | ⚪ | ✅ | ✅ | No (`IDE0051` solo avisa, y solo `private`) |
| Quitar miembros sin usar: campos, constantes, propiedades, indexadores, eventos (ver A.1) | ⚪ | ✅ | ✅ | No (`IDE0051` / `IDE0052` solo avisan) |
| Quitar tipos sin usar: clases, structs, records, módulos, interfaces, enums, delegados (ver A.1) | ⚪ | ✅ | ✅ | No |
| Quitar namespaces vacíos (ver A.3) | 🟢, con el check principal | ✅ | ✅ | No |
| Borrar archivos vacíos, pide confirmación (ver A.3) | 🟢, con el check principal | ✅ | ✅ | No |

> VB: `Imports` sin usar = BC50000 / BC50001; variables sin usar = BC42024 / BC42099. Una variable con valor calculado (`Dim y = Calcular()`) no se quita, porque se perdería la llamada.

### A.1 Quitar código sin usar (métodos, miembros y tipos)

**Check principal** *Código sin usar (C# y VB)*, ⚪, primero de la sección: apagado, las demás opciones se ven deshabilitadas y no se quita nada de la sección aunque esté marcado; encendido, se quita solo lo marcado. Debajo, tres casillas independientes, todas ⚪: **métodos**, **miembros** (campos, constantes, propiedades, indexadores, eventos) y **tipos** (clases, structs, records, módulos de VB, interfaces, enums, delegados). Quita lo que **nada en la solución referencia** (`SymbolFinder.FindReferencesAsync`). Ante la duda, no se borra. No se aplica en un archivo con errores de compilación.

Es un **paso global** que corre antes que el resto de la limpieza, sobre todos los archivos seleccionados a la vez:

1. Con la solución actual busca, en todos los archivos seleccionados, lo que esté activo: código muerto (A.2), métodos, miembros y tipos. Las referencias se buscan en toda la solución.
2. Quita juntos todos los que encontró y arma la solución nueva en memoria.
3. **Verificación:** compila en memoria los proyectos cambiados y los que dependen de ellos (también los archivos no seleccionados) y compara los errores con los de antes. Si aparece un error nuevo, deshace las eliminaciones que lo causan y las marca como no borrables en esta ejecución; si no se puede saber cuál fue, descarta el ciclo entero y termina la fase. Nunca se aplica a VS un resultado con errores nuevos.
4. Vuelve a buscar sobre esa solución nueva, y así hasta que un ciclo no quite nada.

Así una cadena repartida en varios archivos (una clase que solo usa un método, que solo usa un campo, en archivos distintos) sale **en una sola ejecución**, aunque cada elemento se libere en un ciclo distinto. Solo se tocan los archivos seleccionados: lo que se queda sin uso en un archivo no seleccionado sigue ahí hasta que se limpie ese archivo. Un archivo que está en varios proyectos o *target frameworks* pierde algo solo si no se usa en ninguno. No quita elementos que solo se usan entre sí, salvo los tipos de una misma jerarquía (ver *Jerarquías*). Se conservan la sangría, los comentarios de lo que queda, los `#region` / `#if` balanceados (un bloque `#if` inactivo pegado a lo que se quita se queda, y no se quita nada que esté dentro de un `#if` … `#endif`, porque depende de la configuración de compilación), la codificación y los saltos de línea.

**Miembros:** una asignación, un inicializador de objeto o `nameof` cuentan como uso. En `int a, b, c;` solo se quita la variable sin usar. No se quitan campos cuyo inicializador ejecuta código (llamadas, `new`, `await`, `As New`), ni campos, auto-propiedades o eventos de structs o tipos con `[StructLayout]`, ni propiedades de tipos de datos (records, tipos con atributos de serialización o EF, `T` de un `DbSet<T>` o de cualquier genérico, `INotifyPropertyChanged`, `DbContext`, DTOs con solo propiedades, tipos nombrados en markup o `.config` / `.json` / `.resx` / `.settings`).

**Tipos:** las referencias dentro del propio tipo no cuentan, pero sí las de sus miembros desde fuera (métodos de extensión, `using static`, módulos de VB) y las de un `cref`. Un tipo `partial` se quita solo si **todas** sus partes están en los archivos seleccionados y ninguna es código generado. Si era el último tipo de su namespace y algún archivo importa ese namespace, se conserva, salvo que todos esos `using` / `Imports` estén en archivos seleccionados y ya no usen nada del namespace (lo que los usaba se quita en el mismo ciclo): entonces el `using` / `Imports` se quita junto con el tipo, y la verificación los conserva o los deshace juntos. Lo retienen siempre un `using` / `Imports` de un archivo no seleccionado, con alias, `global using`, dentro de un `#if` y las importaciones del proyecto de VB. Un tipo sin uso desde fuera se quita **completo**, con todo su contenido (constructores, propiedades y tipos anidados), salvo que lo cubra una protección **activa** de la tabla de abajo; que sus miembros se usen dentro del propio tipo no cuenta. Siempre se conservan, sin casilla: los tipos con `Main` (o con un tipo anidado que lo tenga) y los nombrados en un `cref` o en código de un `#if` inactivo. Los archivos que quedan sin tipos se listan en el resumen; el namespace vacío y el archivo se tratan en A.3.

**Miembros heredados.** Los métodos, propiedades, indexadores y eventos `abstract` / `virtual` / `override` (`MustOverride` / `Overridable` / `Overrides`), los miembros de interfaz y sus implementaciones (implícitas, explícitas, `Implements` de VB con otro nombre o con varias interfaces, y el miembro de una clase base que implementa la interfaz de una derivada) se evalúan en **grupo**: el miembro con todas sus sobrescrituras e implementaciones, en todos los niveles y en todos los proyectos. El grupo se quita **completo y a la vez** solo si todos sus miembros cumplen:

1. Están declarados en la solución. Si el grupo empieza en .NET o en una librería (`ToString`, `IDisposable.Dispose`, un `Overrides` de `Page` o de `Exception`), no se toca.
2. Están en los archivos seleccionados, sin errores de compilación y en un nivel de acceso marcado (una implementación privada de interfaz cuenta con el nivel del miembro de la interfaz).
3. Ninguno está protegido: si una protección cubre a uno (atributo, nombre en markup o en un string, tipo de datos…), se quedan todos.
4. Nadie los usa fuera de las declaraciones del grupo. Una llamada a través del padre o de la interfaz (`x.Clear()` con `x As ClaseA`) conserva el grupo entero; un `MyBase.Clear()` dentro de un `Overrides` del grupo no cuenta.
5. Ninguno está en un `struct`, es `extern` / `partial`, `Main`, método de patrón, `WithEvents`, propiedad `Default` de VB o tiene un inicializador que ejecuta código.

Si uno no cumple, no se quita ninguno: quitar solo algunos rompería la compilación o cambiaría qué método se ejecuta. Los métodos dependen de *Quitar métodos sin usar*; las propiedades, indexadores y eventos, de *Quitar miembros sin usar*. Los campos y constantes no forman grupos. Todo el grupo comparte la clave de borrado: si la verificación encuentra un error nuevo causado por él, se deshace entero.

```vb
Public MustInherit Class ClaseA
    MustOverride Sub Clear()      ' nadie llama a Clear(): se va este,
End Class

Public Class ClaseB
    Inherits ClaseA
    Public Overrides Sub Clear()  ' este
    End Sub
End Class                         ' y el de ClaseC, en el mismo ciclo
```

**Jerarquías de tipos.** Un uso cuenta solo para el tipo al que se enlaza de verdad (se mira con el modelo semántico): llamar a `Valor` de `ClaseC` no es un uso de `ClaseB`, aunque las dos sobrescriban el `Valor` de su padre, y `x.Clear()` con `x As ClaseA` es un uso de `ClaseA`, no de sus hijas. Si no se puede saber a qué se enlaza, cuenta como uso. Los tipos unidos por `Inherits` / `Implements` (`:` en C#), en todos sus niveles, se evalúan juntos: se parte de los que se podrían quitar (nivel de acceso, protecciones, archivos seleccionados sin errores), se sacan los que se usan desde fuera de ese conjunto y se repite hasta que no cambie (una hija que se queda usa a su padre, así que el padre también se queda). Lo que queda se quita junto, en el mismo ciclo, y la verificación de compilación lo deshace entero si hace falta. No aplica a clases sin relación de herencia que solo se usan entre sí. Con *Proteger tipos que heredan o implementan una interfaz* marcada, las hijas no se quitan.

```text
ClaseA (MustInherit)          Nadie usa nada        -> se van las cinco
├─ ClaseB                     Solo se usa ClaseD    -> quedan ClaseD, ClaseB y ClaseA; se van ClaseC y ClaseE
│   └─ ClaseD                 Solo se usa ClaseA    -> queda ClaseA; se van las hijas y las nietas
└─ ClaseC
    └─ ClaseE
```

**Niveles de acceso** (una casilla por nivel, compartidos por métodos, miembros y tipos; habilitados por el check principal). Cuenta el acceso **efectivo**: un método `public` dentro de una clase anidada `private` es `private`, y `protected` en una clase `sealed` / `NotInheritable` es `private`.

| Nivel (C# / VB) | Por defecto | Riesgo |
|---|---|---|
| `private` / `Private` | 🟢 | Ninguno: si no hay referencias, nadie lo usa (salvo reflexión, ver protecciones) |
| `private protected` / `Private Protected` | 🟢 | Ninguno: solo lo ven derivadas del mismo ensamblado |
| `internal` / `Friend` | ⚪ | No se toca si `InternalsVisibleTo` apunta a un ensamblado que no está en la solución |
| `protected` / `Protected` | ⚪ | Una derivada en otro ensamblado puede usarlo |
| `protected internal` / `Protected Friend` | ⚪ | Los dos anteriores |
| `public` / `Public` | ⚪ | En una librería, quien lo usa no está en la solución |

**Protecciones** (una casilla cada una, todas 🟢). Cada una vale solo mientras está marcada y son independientes: si una está apagada y otra activa también cubre el elemento, se conserva.

**Alcance de los nombres.** Las protecciones por nombre (markup, strings) y las reglas fijas por nombre (`#if` inactivo, `cref`, argumentos genéricos y `typeof` / `GetType` de los tipos de datos) solo cuentan en los proyectos que pueden usar el elemento, no en toda la solución:

1. El proyecto donde está declarado.
2. Los que dependen de él, directa o indirectamente (Web → Negocio → Entidades), en .NET Framework y en .NET moderno.
3. Los que referencian su DLL por ruta en vez de por proyecto (el nombre del archivo coincide con el nombre de ensamblado), y los que dependen de ellos.
4. Los que escriben el **nombre completo** del tipo (`Namespace.Tipo`, con el root namespace de VB) en un string, un archivo de markup o uno de configuración, aunque no lo referencien (`Type.GetType("App.Plugin")`, tipos cargados desde `web.config`). Ese proyecto cuenta para el tipo y para sus miembros.

Un archivo de markup pertenece al proyecto cuya carpeta lo contiene (al más profundo si hay carpetas anidadas; a todos si varios comparten carpeta); también se leen los que el proyecto no incluye. Un archivo vinculado a varios proyectos o *target frameworks* usa la unión de los alcances. Si no se puede saber el alcance, cuenta toda la solución. La búsqueda de referencias reales y los namespaces importados siguen siendo de toda la solución.

```text
Clase Widget en ModuloA.Entidades
├─ ModuloA.Entidades        -> busca (su propio proyecto)
├─ ModuloA.Datos / Negocio  -> busca (la referencian)
├─ Web del ModuloA          -> busca (la referencia)
├─ ModuloB (Web, Negocio)   -> NO busca, salvo que use el nombre completo
└─ Base                     -> NO busca, salvo que la referencie o use el nombre completo
```

| Protección | Se aplica a | Qué conserva |
|---|---|---|
| Referenciados desde markup | Métodos, miembros y tipos | Métodos y miembros cuyo nombre aparece en un archivo de markup de su alcance (su proyecto y los que dependen de él): XAML `Click="…"`, Web Forms `OnClick="…"` / `SelectMethod="…"` / `<%# Metodo() %>`, Razor `@onclick="…"`, Ribbon XML `onAction="…"`; tipos nombrados en markup o en `.config` / `.json` / `.resx` / `.settings` / `.svc` (`Inherits="App.Pagina"`, `type="App.Modulo, App"`). Apagada, las propiedades de un DTO nombrado en markup siguen protegidas (regla de miembros de arriba). Extensiones configurables (por defecto `.aspx;.ascx;.master;.asax;.ashx;.asmx;.skin;.xaml;.axaml;.cshtml;.vbhtml;.razor;.xml`). |
| Event handlers | Solo métodos | Firma `(object sender, XxxEventArgs e)` y métodos de VB con `Handles`. |
| Convenciones de nombres | Solo métodos | `Page_*`, `Application_*`, `Session_*` (Web Forms, `Global.asax`), `OnGet*` / `OnPost*`… (Razor Pages), `ShouldSerializeX` / `ResetX` si existe la propiedad `X`. |
| Puntos de entrada de frameworks | Métodos, miembros y tipos | Métodos no `private` de controllers (MVC, Web API, POCO `*Controller`), hubs de SignalR, `PageModel`, componentes Blazor, `Page` / `UserControl` / `MasterPage`, `HttpApplication`, `WebService`; mensajes de Unity (`Start`, `Update`, `On*`…). Los propios tipos de framework (o los que anidan uno) y los tipos llamados `Startup` (OWIN los busca por nombre). |
| Elementos con atributos | Métodos, miembros y tipos | `[TestMethod]`, `[HttpGet]`, `[WebMethod]`, `[JSInvokable]`… Un tipo se conserva si él, un tipo anidado o cualquiera de sus miembros tiene uno. Los informativos (`[Obsolete]`, `[DebuggerStepThrough]`, `[SuppressMessage]`…) no protegen. **Apagada**, se pueden borrar clases de test, `<Serializable>` o mapeadas por atributos que solo se usan por reflexión. |
| Nombres usados en strings | Métodos, miembros y tipos | Nombres en un string de C# / VB de su alcance. Reflexión (`GetMethod("Nombre")`), `Invoke("Nombre")`, `SelectMethod = "Nombre"`, `Type.GetType("App.Nombre")`. |
| Tipos que heredan o implementan una interfaz | Solo tipos | Tipos con clase base o interfaces en su declaración (se pueden crear por reflexión, DI o plugins). Los enums no cuentan. |

**Nunca se quitan** (sin casilla, porque romperían la compilación o el contrato del tipo): `extern` / `Declare`, `partial`, `Main`, constructores (también `private` y `static`), operadores, conversiones, finalizadores, métodos de patrón (`GetEnumerator`, `Dispose`, `Deconstruct`, `GetAwaiter`, `Add`, `Select`, `Where`…), valores de un enum (el enum entero sí, si nadie lo usa), parámetros (también los posicionales de un record y sus propiedades), campos `WithEvents` y propiedades `Default` de VB, y nombres que aparecen en código `#if` inactivo o en un `cref`. Tampoco se quita el tipo que contiene `Main`, `Startup`, controllers, hubs, páginas, componentes, clases de pruebas ni tipos nombrados en markup, strings, atributos o `#if`.

Antes:
```csharp
public class Pedido
{
    public void Guardar() { Validar(); }
    private void Validar() { }
    private void CalcularViejo() { Redondear(); }
    private void Redondear() { }
    private void btnGuardar_Click(object sender, EventArgs e) { }
}
```
Después:
```csharp
public class Pedido
{
    public void Guardar() { Validar(); }
    private void Validar() { }
    private void btnGuardar_Click(object sender, EventArgs e) { }
}
```
```vb
' Se conserva: Handles conecta el evento sin que nadie llame al método.
Private Sub btnGuardar_Click(sender As Object, e As EventArgs) Handles btnGuardar.Click
End Sub
```

Ejemplo en VB (quitar y ordenar `Imports`, quitar variable sin usar).

Antes:
```vb
Imports System.Text
Imports System.Collections.Generic
Imports System

Public Sub Procesar()
    Dim temporal As Integer
    Console.WriteLine("Listo")
End Sub
```
Después:
```vb
Imports System

Public Sub Procesar()
    Console.WriteLine("Listo")
End Sub
```

### A.2 Quitar código muerto dentro de métodos

Tres casillas independientes en la sección *Código sin usar*, todas ⚪, que dependen del check principal (A.1): **código inalcanzable**, **funciones locales sin usar** (C#) y **etiquetas sin usar**. No usan los niveles de acceso ni las protecciones; tienen sus propias reglas. Corren dentro del paso global de A.1, con la misma verificación de compilación, aunque las casillas de métodos, miembros y tipos estén apagadas.

- **Código inalcanzable:** solo las sentencias que siguen a `return`, `throw`, `break`, `continue`, `goto` / `Exit` / `Return` en el mismo bloque y que el análisis de flujo de Roslyn confirma como inalcanzables. Se detiene en una etiqueta, en un `yield` y en una directiva `#if` / `#region`, y conserva las funciones locales y las declaraciones que se usan en código alcanzable.
- **Funciones locales sin usar** (C#). Las que tienen atributos o son `extern` se conservan.
- **Etiquetas sin usar:** en C# se quita la etiqueta y se deja la sentencia. En VB solo si está sola en su línea y el método no usa `On Error`, `Resume` ni `Erl`.

Antes:
```csharp
public int Calcular()
{
    return 1;
    Registrar();
}
```
Después:
```csharp
public int Calcular()
{
    return 1;
}
```

### A.3 Limpieza de lo que queda vacío

Dos casillas al final de la sección *Código sin usar*, las dos 🟢, que dependen del check principal (A.1): como el principal está apagado por defecto, no corren hasta encenderlo. Cada una funciona sola, aunque no haya otra casilla marcada.

**Quitar namespaces vacíos.** Quita los `namespace X { }` / `namespace X;` de C# y los `Namespace X … End Namespace` de VB sin nada dentro: los que deja vacíos esta limpieza (después de quitar su último tipo) y los que ya estaban vacíos en los archivos seleccionados. Vacío significa sin tipos ni otros namespaces con contenido; un namespace que solo tiene namespaces vacíos se va entero. Corre dentro del paso global de A.1, con la misma verificación de compilación: si aparece un error nuevo, se deshace.

- Se conserva si dentro hay código en `#if`, cualquier otra directiva (`#region`…) o un comentario, y en C# si tiene `extern alias`.
- Si el mismo namespace tiene tipos en otro archivo, este bloque vacío se quita. Si es la última declaración del namespace (no queda ningún tipo suyo en el proyecto) y algún archivo lo importa (`using` / `Imports`) o lo importan los Imports del proyecto VB, se conserva.
- Un comentario antes del namespace (por ejemplo, el encabezado de licencia) se queda en el archivo.

Antes (`ClaseA.vb`, con *Quitar tipos sin usar*):
```vb
Namespace General
    ''' <summary>
    ''' Ejemplo
    ''' </summary>
    Public Class ClaseA
    End Class
End Namespace
```
Después: el archivo queda vacío (primero sale la clase y, en el ciclo siguiente, el namespace) y se ofrece borrarlo.

**Borrar archivos vacíos (pide confirmación).** Después de toda la limpieza, un archivo seleccionado se puede borrar solo si no le queda nada útil: espacios, `using` / `Imports` normales, `Option` de VB, el encabezado de licencia (comentarios antes de la primera línea de código) y, si *Quitar namespaces vacíos* está desmarcado, namespaces vacíos. También entran los que ya estaban vacíos (por ejemplo, de limpiezas anteriores).

Nunca se borra un archivo que:

- tiene tipos, instrucciones de nivel superior, `global using`, `extern alias` o atributos de ensamblado o módulo (`AssemblyInfo`);
- tiene código en `#if`, otras directivas o comentarios que no sean el encabezado (puede ser código comentado);
- es código generado, un `.Designer`, un code-behind (`.aspx.vb`, `.ascx.cs`, `.xaml.cs`…) o tiene archivos dependientes (`DependentUpon`), o depende de otro;
- no está entre los archivos seleccionados;
- está vinculado (`Link`) desde fuera de la carpeta del proyecto;
- es de solo lectura, tenía cambios sin guardar antes de la limpieza o no pertenece a ningún proyecto;
- hace falta para compilar: antes de preguntar se compila la solución en memoria sin los archivos, y los que causan un error nuevo salen de la lista.

Cómo se borran:

1. Primero se aplica la limpieza de código, como siempre.
2. Después aparece **una sola ventana** con la lista de archivos. El botón por defecto es **No**.
3. **No** o **Cancelar**: no se borra ningún archivo y el resto de la limpieza se conserva.
4. **Sí**: cada archivo va a la papelera de reciclaje y sale de su proyecto a través del sistema de proyectos de Visual Studio (nunca `File.Delete` a secas). En un `.vbproj` / `.csproj` antiguo desaparece su `<Compile Include>` y el proyecto se guarda; un proyecto SDK lo suelta solo porque lo incluye por comodines. Si uno falla, se sigue con los demás y el fallo sale en el resumen.

**La limpieza al guardar nunca borra archivos ni muestra la ventana.** El resumen indica cuántos namespaces vacíos se quitaron y qué archivos se borraron; los que quedaron sin tipos y no se borraron se siguen listando.

---

## B. Universales — cualquier archivo

Aplican a **todos** los tipos de archivo (C#, VB, aspx, ascx, master, asax, cshtml, razor, html, xml, config, webinfo, props, xaml, css, js, ts, json…) y **en las tres vías**:
- **Roslyn**, en segundo plano.
- **Editor invisible**, después de *Format Document* y antes de guardar.
- **Editor visible**, después de *Format Document* y antes de guardar.

Ninguna toca el contenido de strings multilínea, template strings (`` `…` ``), código deshabilitado (`#if false`) ni bloques `<pre>`, `<textarea>`, `<script>` o CDATA.

| # | Regla | Por defecto | Parámetros | Estado | VS nativo |
|---|---|---|---|---|---|
| 1.1 | Quitar líneas en blanco consecutivas | 🟢 | Máximo de líneas en blanco seguidas (**1**) | ✅ | No (`IDE2000` experimental, solo C#/VB) |
| 1.2 | Quitar líneas en blanco al inicio del archivo | 🟢 | — | ✅ | No |
| 1.3 | Quitar líneas en blanco al final del archivo | 🟢 | — | ✅ | No |
| 2.1 | Quitar espacios al final de línea | 🟢 | — | ✅ | Parcial (`trim_trailing_whitespace`) |
| 2.2 | Exactamente un salto de línea al final del archivo | 🟢 | — | ✅ | Parcial (`insert_final_newline` solo agrega) |

### 1.1 Quitar líneas en blanco consecutivas

Antes:
```csharp
int a = 1;



int b = 2;
```
Después:
```csharp
int a = 1;

int b = 2;
```

### 1.2 Quitar líneas en blanco al inicio del archivo

Antes:
```xml


<configuration>
```
Después:
```xml
<configuration>
```

### 1.3 Quitar líneas en blanco al final del archivo

Antes:
```vb
    End Sub
End Class



```
Después:
```vb
    End Sub
End Class
```

### 2.1 Quitar espacios al final de línea

En el ejemplo, `·` representa un espacio.

Antes:
```html
<div class="panel">···
    <span>Total</span>··
</div>
```
Después:
```html
<div class="panel">
    <span>Total</span>
</div>
```

### 2.2 Exactamente un salto de línea al final del archivo

`⏎` representa un salto de línea.

Antes (sin salto final, o con varios):
```css
}⏎⏎⏎
```
Después:
```css
}⏎
```

---

## C. Por lenguaje o tipo

### C.1 C# y VB (Roslyn)

| # | Regla | Por defecto | Parámetros | Estado |
|---|---|---|---|---|
| 1.4 | Quitar línea en blanco después de abrir un bloque | 🟢 | — | ✅ |
| 1.5 | Quitar línea en blanco antes de cerrar un bloque | 🟢 | — | ✅ |
| 1.6 | Quitar líneas en blanco después de atributos | 🟢 | — | ✅ |
| 1.7 | Quitar líneas en blanco entre llamadas encadenadas | 🟢 | — | ✅ |
| 3.1 | Línea en blanco entre miembros | 🟢 | Tipos de miembro (métodos, propiedades, constructores, clases, enums, eventos) | ✅ |
| 3.2 | Línea en blanco alrededor de regiones | ⚪ | — | ✅ |
| 3.3 | Línea en blanco antes de cada `case` / `Case` | ⚪ | — | ✅ |
| 3.4 | Línea en blanco antes de comentarios de una línea | 🟢 | — | ✅ |
| 3.5 | Línea en blanco después de `using` / `Imports` | 🟢 | — | ✅ |
| 4.1 | Quitar todas las regiones | ⚪ | — | ✅ |
| 4.2 | Actualizar el texto de `#endregion` / `#End Region` | ⚪ | — | ✅ |
| 4.3 | Quitar regiones vacías | 🟢 | — | ✅ |
| 5.1 | Reorganizar miembros por tipo y acceso | ⚪ | Orden de tipos y de accesos | ✅ |
| 5.2 | Accessors todos en una línea o todos multilínea | ⚪ | — | ✅ |
| 6.1 | Reajustar comentarios al ancho de línea | ⚪ | Ancho (**120**) | ✅ |
| 6.2 | Espacio después de `//` / `'` | ⚪ | — | ✅ |

Notas por lenguaje:
- **1.6** en VB: una línea en blanco después de un atributo es error de compilación, así que en la práctica solo se ve en C#.
- **1.7** solo C#: en VB las líneas que empiezan con `.` son de bloques `With` y separarlas es válido.
- **5.1** no reordena los campos entre sí (su orden de inicialización importa), ni toca structs, tipos con `[StructLayout]` o tipos con directivas (`#region`, `#if`) entre sus miembros.
- **5.2** solo C#: en VB `Get` / `Set` siempre son multilínea.
- **6.1** solo parte líneas largas; nunca une líneas cortas.

#### 1.4 Quitar línea en blanco después de abrir un bloque

Antes:
```csharp
public void Guardar()
{

    Validar();
}
```
```vb
Public Sub Guardar()

    Validar()
End Sub
```
Después:
```csharp
public void Guardar()
{
    Validar();
}
```
```vb
Public Sub Guardar()
    Validar()
End Sub
```

#### 1.5 Quitar línea en blanco antes de cerrar un bloque

Antes:
```csharp
public void Guardar()
{
    Validar();

}
```
```vb
Public Sub Guardar()
    Validar()

End Sub
```
Después:
```csharp
public void Guardar()
{
    Validar();
}
```
```vb
Public Sub Guardar()
    Validar()
End Sub
```

#### 1.6 Quitar líneas en blanco después de atributos

Antes:
```csharp
[HttpPost]

public IActionResult Guardar()
```
```vb
<WebMethod()>

Public Function Guardar() As String
```
Después:
```csharp
[HttpPost]
public IActionResult Guardar()
```
```vb
<WebMethod()>
Public Function Guardar() As String
```

#### 1.7 Quitar líneas en blanco entre llamadas encadenadas

Antes:
```csharp
var activos = clientes
    .Where(c => c.Activo)

    .OrderBy(c => c.Nombre)
    .ToList();
```
Después:
```csharp
var activos = clientes
    .Where(c => c.Activo)
    .OrderBy(c => c.Nombre)
    .ToList();
```

#### 3.1 Línea en blanco entre miembros

Antes:
```csharp
public string Nombre { get; set; }
public void Guardar()
{
}
public void Eliminar()
{
}
```
Después:
```csharp
public string Nombre { get; set; }

public void Guardar()
{
}

public void Eliminar()
{
}
```

#### 3.2 Línea en blanco alrededor de regiones

Antes:
```csharp
private int _id;
#region Métodos
public void Guardar() { }
#endregion
}
```
Después:
```csharp
private int _id;

#region Métodos

public void Guardar() { }

#endregion
}
```

#### 3.3 Línea en blanco antes de cada `case` / `Case`

Antes:
```csharp
switch (estado)
{
    case 1:
        Activar();
        break;
    case 2:
        Desactivar();
        break;
}
```
Después:
```csharp
switch (estado)
{
    case 1:
        Activar();
        break;

    case 2:
        Desactivar();
        break;
}
```

#### 3.4 Línea en blanco antes de comentarios de una línea

Antes:
```csharp
Validar();
// Guardar en la base de datos
_repositorio.Guardar(cliente);
```
```vb
Validar()
' Guardar en la base de datos
_repositorio.Guardar(cliente)
```
Después:
```csharp
Validar();

// Guardar en la base de datos
_repositorio.Guardar(cliente);
```
```vb
Validar()

' Guardar en la base de datos
_repositorio.Guardar(cliente)
```

#### 3.5 Línea en blanco después de `using` / `Imports`

Antes:
```csharp
using System;
using System.Linq;
namespace Ventas
{
```
```vb
Imports System.Data
Public Class Cliente
```
Después:
```csharp
using System;
using System.Linq;

namespace Ventas
{
```
```vb
Imports System.Data

Public Class Cliente
```

#### 4.1 Quitar todas las regiones

Quita `#region` / `#endregion` (`#Region` / `#End Region` en VB) y conserva el contenido.

Antes:
```csharp
#region Propiedades
public string Nombre { get; set; }
#endregion
```
Después:
```csharp
public string Nombre { get; set; }
```

#### 4.2 Actualizar el texto de `#endregion` / `#End Region`

Antes:
```csharp
#region Validaciones
...
#endregion
```
Después:
```csharp
#region Validaciones
...
#endregion Validaciones
```

#### 4.3 Quitar regiones vacías

Antes:
```csharp
#region Eventos
#endregion
```
```vb
#Region "Eventos"
#End Region
```
Después: se eliminan por completo.

#### 5.1 Reorganizar miembros por tipo y acceso

Orden configurable. Por defecto: campos → constructores → propiedades → métodos; dentro de cada grupo, `public` → `private`.

Antes:
```csharp
public class Cliente
{
    public void Guardar() { }
    private int _id;
    public string Nombre { get; set; }
    public Cliente() { }
}
```
Después:
```csharp
public class Cliente
{
    private int _id;

    public Cliente() { }

    public string Nombre { get; set; }

    public void Guardar() { }
}
```

#### 5.2 Accessors todos en una línea o todos multilínea

Antes:
```csharp
public int Edad
{
    get { return _edad; }
    set
    {
        _edad = value;
    }
}
```
Después:
```csharp
public int Edad
{
    get { return _edad; }
    set { _edad = value; }
}
```

#### 6.1 Reajustar comentarios al ancho de línea

Ejemplo con ancho de 60 caracteres.

Antes:
```csharp
// Este método valida el cliente, revisa que tenga documento y correo, y luego lo guarda en la base de datos.
```
Después:
```csharp
// Este método valida el cliente, revisa que tenga
// documento y correo, y luego lo guarda en la base de
// datos.
```

#### 6.2 Espacio después de `//` / `'`

Antes:
```csharp
//Guardar cliente
```
```vb
'Guardar cliente
```
Después:
```csharp
// Guardar cliente
```
```vb
' Guardar cliente
```

### C.2 Markup — Web Forms, Razor, HTML, XML / Config, XAML

| # | Regla | Por defecto | Estado |
|---|---|---|---|
| 1.8 | Quitar líneas en blanco justo dentro de una etiqueta | 🟢 | ✅ |
| 7.2 | Quitar comentarios vacíos `<!-- -->` | 🟢 | ✅ |

#### 1.8 Quitar líneas en blanco justo dentro de una etiqueta

Antes:
```html
<div class="panel">

    <asp:Label ID="lblNombre" runat="server" />

</div>
```
Después:
```html
<div class="panel">
    <asp:Label ID="lblNombre" runat="server" />
</div>
```

#### 7.2 Quitar comentarios vacíos

Antes:
```html
<div>
    <!-- -->
    <span>Total</span>
</div>
```
Después:
```html
<div>
    <span>Total</span>
</div>
```

---

## D. SQL — T-SQL (Visual Studio y SSMS)

Los archivos `.sql` se formatean con **ScriptDOM**, el mismo motor del *Format SQL* de SSMS 22.7+: en segundo plano, sin abrir el editor. Después se aplican las reglas universales (B).

| Regla | Por defecto | Estado |
|---|---|---|
| Formatear T-SQL (las 60 opciones de ScriptDOM) | 🟢 | ✅ |
| Universales (B) | 🟢 | ✅ |

### Antes / después

Con las opciones por defecto de CodeSweep (mayúsculas, tabs, cláusulas con sangría, `;`):

Antes:
```sql
select a,b from dbo.Clientes where activo=1
GO
```
Después:
```sql
SELECT
	a,
	b
FROM
	dbo.Clientes
WHERE
	activo = 1;

GO
```

### De dónde sale cada opción

Para cada una de las 60 propiedades de ScriptDOM, gana la primera fuente que la define:

1. **`.editorconfig`**, sección `[*.sql]`, con las mismas claves que documenta SSMS: `keyword_casing`, `indentation_size`, `comma_placement`, `new_line_before_from_clause`… ([lista completa](https://learn.microsoft.com/ssms/scripting/format-t-sql)).
   - Las claves se comparan sin `_` ni mayúsculas: `newline_formatted_index_definition` y `new_line_formatted_index_definition` son la misma.
   - También acepta las que SSMS no documenta: `include_semicolons`, `persist_trailing_go`, `allow_external_library_paths` y `allow_external_language_paths`.
2. **Opciones del producto**: en SSMS, *Tools → Options → SQL Formatter*. Si el usuario no las cambió, cuenta el default de SSMS.
3. **Opciones de CodeSweep**: *Tools → Options → CodeSweep → Formateador SQL (ScriptDOM)*.

```ini
[*.sql]
keyword_casing = lowercase
indentation_mode = spaces
indentation_size = 2
```

### Qué opciones muestra CodeSweep

CodeSweep solo muestra las opciones que el producto **no** tiene: lo detecta solo al arrancar, sin lista fija en el código.

| Producto | Opciones de formato SQL propias | CodeSweep muestra |
|---|---|---|
| Visual Studio 2022 / 2026 | Ninguna | Las 58 |
| SSMS 22.10 | 54 (*SQL Formatter*) | 4: `IncludeSemicolons`, `PersistTrailingGo`, `AllowExternalLibraryPaths`, `AllowExternalLanguagePaths` |

### Protecciones

- **Versión de ScriptDOM:** siempre se usa el de CodeSweep (180.154), también en SSMS, que trae una versión anterior.
- **Scripts que no se formatean:** los que tienen errores de sintaxis o comandos SQLCMD (`:setvar`, `:r`). En el resumen aparece el motivo, con línea y columna, y las reglas universales se aplican igual.
- **Resultado descartado:** si perdería comentarios o no vuelve a compilar.
- **Strings y comentarios:** las reglas universales no tocan los strings (`'…'`), los identificadores `"…"` / `[…]` de varias líneas ni los comentarios `/* */` anidados.
- **Archivo abierto** (también una ventana de consulta de SSMS sin guardar): se cambia el texto del editor y el usuario guarda. **Archivo cerrado:** se escribe en disco con su misma codificación y BOM.

### Limitación conocida

`include_semicolons = false` no tiene efecto: ScriptDOM 180.154 agrega el `;` igual. Viene de la librería, no de CodeSweep.

---

## Fuera de alcance

| # | Regla | Motivo |
|---|---|---|
| 7.1 | Formatear XML / .config sin abrir ventana | Ya lo resuelve el **editor visible** (CodeSweep pregunta antes de abrirlo). Solo se pasaría a segundo plano si VS expone el mismo formateador XML para usarlo desde código; con un formateador propio el resultado no sería igual al de VS. |

## Ya cubierto por VS (CodeSweep no lo repite)

| Regla | Dónde está en VS |
|---|---|
| Sangría, espacios alrededor de operadores, posición de llaves | *Format Document* / `.editorconfig` (CodeSweep lo ejecuta con la regla *Formatear documento*) |
| `var` vs tipo explícito, `this.`, expresiones con `=>` | *Code Cleanup* + `.editorconfig` |
| Agregar modificadores de acceso explícitos | *Code Cleanup* (`IDE0040`) |
| Encabezado de archivo en C# / VB | *Code Cleanup* (`IDE0073`, `file_header_template`) |

## Dónde se configura cada grupo

*Tools → Options → CodeSweep* (VS 2026 y SSMS 22: interfaz moderna; VS 2022: página clásica):

| Sección | Reglas | En SSMS |
|---|---|---|
| Roslyn (C# y VB) | A | Oculta |
| Código sin usar (C# y VB) | Check principal + A.1 (métodos, miembros y tipos) + A.2 (inalcanzable, funciones locales, etiquetas) + niveles de acceso, protecciones y extensiones de markup + A.3 (namespaces vacíos, archivos vacíos) | Oculta |
| Espacios (todos los archivos) | B: 1.1 (+ máximo de líneas), 1.2, 1.3, 2.1, 2.2 | Visible |
| SQL | D: activar el formato T-SQL | Visible |
| Formateador SQL (ScriptDOM) | D: las opciones que el producto no tiene | Solo las 4 que SSMS no tiene |
| C# y VB | C.1 (+ tipos de miembro, orden de tipos y accesos, ancho de comentarios) | Oculta |
| Markup | C.2: 1.8, 7.2 | Oculta |
| Tipos de archivo | Qué archivos entran al cleanup + exclusiones | Solo SQL y exclusiones |

Orden en que se aplican:
- **C# / VB:** código sin usar (A.2 código muerto, A.1 métodos, miembros y tipos: paso global sobre todos los archivos seleccionados, en ciclos verificados hasta que no quede nada) → después, archivo por archivo: variables → usings → ordenar usings → reorganizar (5.1) → accessors (5.2) → regiones (4.x) → líneas en blanco (1.4–1.7, 3.x) → comentarios (6.x) → formatear → universales (B).
- **SQL:** formatear con ScriptDOM (D) → universales (B).
- **Demás archivos:** *Format Document* del editor → markup (C.2) → universales (B), antes de guardar.
