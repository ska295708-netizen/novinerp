package ir.novinerp.mobile.ui.screens

import android.Manifest
import android.content.pm.PackageManager
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.annotation.OptIn as AndroidOptIn
import androidx.camera.core.CameraSelector
import androidx.camera.core.ExperimentalGetImage
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.Preview
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Print
import androidx.compose.material.icons.filled.QrCodeScanner
import androidx.compose.material.icons.filled.Search
import androidx.compose.material3.Button
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExposedDropdownMenuBox
import androidx.compose.material3.ExposedDropdownMenuDefaults
import androidx.compose.material3.FilterChip
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.MenuAnchorType
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.viewmodel.compose.viewModel
import com.google.mlkit.vision.barcode.BarcodeScanning
import com.google.mlkit.vision.common.InputImage
import ir.novinerp.mobile.NovinApp
import ir.novinerp.mobile.data.AppJson
import ir.novinerp.mobile.data.InventoryPostRequest
import ir.novinerp.mobile.data.ItemScan
import ir.novinerp.mobile.data.LabelPrinter
import ir.novinerp.mobile.data.LabelRequest
import ir.novinerp.mobile.data.LookupItem
import ir.novinerp.mobile.data.Perm
import ir.novinerp.mobile.ui.components.MessageBar
import ir.novinerp.mobile.ui.components.SectionCard
import ir.novinerp.mobile.ui.theme.AppColors
import ir.novinerp.mobile.util.fmt
import java.util.concurrent.Executors

/** اسکن بارکد/QR کالا، مشاهده موجودی و ثبت سریع تراکنش انبار. */
class ScannerViewModel(app: NovinApp) : BaseViewModel(app) {
    var code by mutableStateOf("")
    var item by mutableStateOf<ItemScan?>(null)
        private set
    var warehouses by mutableStateOf<List<LookupItem>>(emptyList())
        private set
    var printers by mutableStateOf<List<LabelPrinter>>(emptyList())
        private set
    val canPost get() = session.can(Perm.InventoryPost)
    private var lastScanned: String? = null

    init {
        launchSafe(showBusy = false) {
            warehouses = api.lookup("warehouses")
            printers = runCatching { api.labelPrinters() }.getOrDefault(emptyList())
        }
    }

    fun onScanned(value: String) {
        if (value == lastScanned || busy) return
        lastScanned = value
        code = value
        lookup()
    }

    fun lookup() {
        if (code.isBlank()) return
        launchSafe { item = api.scan(code.trim()) }
    }

    fun post(type: String, warehouseId: String, qty: Double, toWarehouse: String?, lot: String?, remarks: String?) {
        val it = item ?: return
        launchSafe {
            val request = InventoryPostRequest(type, it.itemId, warehouseId, qty, toWarehouseId = toWarehouse, lotNumber = lot?.ifBlank { null }, remarks = remarks?.ifBlank { null })
            val body = AppJson.encodeToString(InventoryPostRequest.serializer(), request)
            if (send("تراکنش انبار ${it.code} (${qty.fmt(2)})", "api/v1/inventory/transactions", body) { key -> api.postInventory(request, key) })
                item = api.scan(it.code)
        }
    }

    /** چاپ برچسب کالای اسکن‌شده روی چاپگر حرارتی شبکه‌ای. */
    fun printLabel(printer: String, copies: Int, symbology: String) {
        val it = item ?: return
        launchSafe {
            info = api.printLabels(LabelRequest("item", listOf(it.itemId), "medium", symbology, copies, printer)).message
        }
    }

    fun reset() {
        item = null
        code = ""
        lastScanned = null
        clearMessages()
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ScannerScreen() {
    val context = LocalContext.current
    val app = NovinApp.of(context)
    val vm: ScannerViewModel = viewModel { ScannerViewModel(app) }
    var hasCamera by remember { mutableStateOf(ContextCompat.checkSelfPermission(context, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED) }
    var cameraOn by remember { mutableStateOf(true) }
    val launcher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { hasCamera = it }

    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
        item {
            if (cameraOn && vm.item == null) {
                if (hasCamera) {
                    Box(Modifier.fillMaxWidth().height(260.dp).clip(RoundedCornerShape(16.dp))) {
                        BarcodeCamera { vm.onScanned(it) }
                    }
                } else {
                    Button(onClick = { launcher.launch(Manifest.permission.CAMERA) }, modifier = Modifier.fillMaxWidth()) {
                        Icon(Icons.Filled.QrCodeScanner, null); Text(" اجازه دسترسی به دوربین")
                    }
                }
            }
            OutlinedTextField(
                vm.code, { vm.code = it }, label = { Text("کد کالا / بارکد") }, singleLine = true, modifier = Modifier.fillMaxWidth().padding(top = 8.dp),
                trailingIcon = { IconButton(onClick = { vm.lookup() }) { Icon(Icons.Filled.Search, "جستجو") } },
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Ascii, imeAction = ImeAction.Search),
                keyboardActions = KeyboardActions(onSearch = { vm.lookup() })
            )
            MessageBar(vm.error, true)
            MessageBar(vm.info, false)
        }
        vm.item?.let {
            item {
                SectionCard(title = it.name) {
                    InfoRow("کد", it.code)
                    it.barcode?.let { b -> InfoRow("بارکد", b) }
                    InfoRow("نوع", it.type)
                    InfoRow("موجودی کل", "${it.onHand.fmt(2)} ${it.uom ?: ""}")
                    HorizontalDivider(Modifier.padding(vertical = 8.dp))
                    if (it.balances.isEmpty()) Text("موجودی ندارد.", color = AppColors.Muted)
                    it.balances.forEach { b ->
                        Row(Modifier.fillMaxWidth().padding(vertical = 2.dp)) {
                            Text(b.warehouse + (b.lot?.let { l -> " · بچ $l" } ?: ""), Modifier.weight(1f), style = MaterialTheme.typography.bodySmall)
                            Text(b.quantity.fmt(2), fontWeight = FontWeight.Bold, color = if (b.belowReorder) AppColors.Danger else MaterialTheme.colorScheme.onSurface)
                        }
                    }
                    Button(onClick = { vm.reset() }, modifier = Modifier.fillMaxWidth().padding(top = 10.dp)) {
                        Icon(Icons.Filled.QrCodeScanner, null); Text(" اسکن کالای بعدی")
                    }
                }
            }
            if (vm.printers.isNotEmpty()) item { PrintCard(vm) }
            if (vm.canPost) item { PostCard(vm) }
        }
    }
}

@Composable
private fun PrintCard(vm: ScannerViewModel) {
    var printer by remember { mutableStateOf(vm.printers.first().name) }
    var copies by remember { mutableStateOf(1) }
    var symbology by remember { mutableStateOf("qr") }
    SectionCard(title = "چاپ برچسب") {
        LookupDropdown("چاپگر", vm.printers.map { LookupItem(it.name, "${it.name} (${it.address})") }, LookupItem(printer, printer)) { printer = it.id }
        LazyRow(horizontalArrangement = Arrangement.spacedBy(6.dp), modifier = Modifier.padding(vertical = 8.dp)) {
            items(listOf("qr" to "QR", "code128" to "Code 128", "datamatrix" to "DataMatrix")) { (k, t) ->
                FilterChip(selected = symbology == k, onClick = { symbology = k }, label = { Text(t) })
            }
        }
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text("تعداد: ", Modifier.weight(1f))
            IconButton(onClick = { if (copies > 1) copies-- }) { Text("−", style = MaterialTheme.typography.titleLarge) }
            Text(copies.toDouble().fmt(0), fontWeight = FontWeight.Bold)
            IconButton(onClick = { if (copies < 50) copies++ }) { Text("+", style = MaterialTheme.typography.titleLarge) }
        }
        Button(onClick = { vm.printLabel(printer, copies, symbology) }, enabled = !vm.busy, modifier = Modifier.fillMaxWidth()) {
            Icon(Icons.Filled.Print, null); Text(" چاپ برچسب")
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun PostCard(vm: ScannerViewModel) {
    val types = listOf("AdjustmentIn" to "تعدیل مثبت", "AdjustmentOut" to "تعدیل منفی", "Transfer" to "انتقال", "CycleCount" to "شمارش",
        "Scrap" to "ضایعات", "PurchaseReceipt" to "رسید خرید")
    var type by remember { mutableStateOf("AdjustmentIn") }
    var warehouse by remember { mutableStateOf(vm.item?.balances?.firstOrNull()?.let { LookupItem(it.warehouseId, it.warehouse) } ?: vm.warehouses.firstOrNull()) }
    var target by remember { mutableStateOf<LookupItem?>(null) }
    var qty by remember { mutableStateOf("") }
    var lot by remember { mutableStateOf("") }
    var remarks by remember { mutableStateOf("") }

    SectionCard(title = "ثبت تراکنش انبار") {
        LazyRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            items(types) { (k, t) -> FilterChip(selected = type == k, onClick = { type = k }, label = { Text(t) }) }
        }
        Column(verticalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.padding(top = 8.dp)) {
            LookupDropdown("انبار", vm.warehouses, warehouse) { warehouse = it }
            if (type == "Transfer") LookupDropdown("انبار مقصد", vm.warehouses.filter { it.id != warehouse?.id }, target) { target = it }
            OutlinedTextField(qty, { qty = it }, label = { Text(if (type == "CycleCount") "مقدار شمارش‌شده" else "مقدار") }, singleLine = true,
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal), modifier = Modifier.fillMaxWidth())
            OutlinedTextField(lot, { lot = it }, label = { Text("شماره بچ/لات (اختیاری)") }, singleLine = true, modifier = Modifier.fillMaxWidth())
            OutlinedTextField(remarks, { remarks = it }, label = { Text("توضیحات") }, modifier = Modifier.fillMaxWidth())
            val q = qty.toDoubleOrNull()
            Button(
                enabled = !vm.busy && q != null && q >= 0 && warehouse != null && (type != "Transfer" || target != null),
                onClick = { vm.post(type, warehouse!!.id, q!!, target?.id, lot, remarks); qty = "" },
                modifier = Modifier.fillMaxWidth()
            ) { Text("ثبت") }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun LookupDropdown(label: String, options: List<LookupItem>, selected: LookupItem?, onSelect: (LookupItem) -> Unit) {
    var open by remember { mutableStateOf(false) }
    ExposedDropdownMenuBox(expanded = open, onExpandedChange = { open = it }) {
        OutlinedTextField(
            value = selected?.text ?: "", onValueChange = {}, readOnly = true, label = { Text(label) },
            trailingIcon = { ExposedDropdownMenuDefaults.TrailingIcon(open) },
            modifier = Modifier.fillMaxWidth().menuAnchor(MenuAnchorType.PrimaryNotEditable)
        )
        ExposedDropdownMenu(expanded = open, onDismissRequest = { open = false }) {
            options.forEach { o -> DropdownMenuItem(text = { Text(o.text) }, onClick = { open = false; onSelect(o) }) }
        }
    }
}

/** پیش‌نمایش دوربین با تحلیل بارکد (ML Kit) — پشتیبانی از QR، Code128، EAN، DataMatrix و ... */
@AndroidOptIn(ExperimentalGetImage::class)
@Composable
fun BarcodeCamera(onBarcode: (String) -> Unit) {
    val context = LocalContext.current
    val lifecycleOwner = LocalLifecycleOwner.current
    val executor = remember { Executors.newSingleThreadExecutor() }
    val scanner = remember { BarcodeScanning.getClient() }
    val providerFuture = remember { ProcessCameraProvider.getInstance(context) }

    AndroidView(modifier = Modifier.fillMaxSize(), factory = { ctx ->
        val view = PreviewView(ctx)
        providerFuture.addListener({
            val provider = providerFuture.get()
            val preview = Preview.Builder().build().also { it.setSurfaceProvider(view.surfaceProvider) }
            val analysis = ImageAnalysis.Builder().setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST).build()
            analysis.setAnalyzer(executor) { proxy: ImageProxy ->
                val media = proxy.image
                if (media == null) {
                    proxy.close()
                    return@setAnalyzer
                }
                scanner.process(InputImage.fromMediaImage(media, proxy.imageInfo.rotationDegrees))
                    .addOnSuccessListener { codes -> codes.firstOrNull { !it.rawValue.isNullOrBlank() }?.rawValue?.let(onBarcode) }
                    .addOnCompleteListener { proxy.close() }
            }
            runCatching {
                provider.unbindAll()
                provider.bindToLifecycle(lifecycleOwner, CameraSelector.DEFAULT_BACK_CAMERA, preview, analysis)
            }
        }, ContextCompat.getMainExecutor(ctx))
        view
    })

    DisposableEffect(Unit) {
        onDispose {
            runCatching { providerFuture.get().unbindAll() }
            scanner.close()
            executor.shutdown()
        }
    }
}
