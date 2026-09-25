package ir.novinerp.mobile.ui.screens

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Dns
import androidx.compose.material.icons.filled.Lock
import androidx.compose.material.icons.filled.Person
import androidx.compose.material.icons.filled.Security
import androidx.compose.material.icons.filled.Visibility
import androidx.compose.material.icons.filled.VisibilityOff
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextDirection
import androidx.compose.ui.unit.dp
import androidx.lifecycle.viewmodel.compose.viewModel
import ir.novinerp.mobile.NovinApp
import ir.novinerp.mobile.R
import ir.novinerp.mobile.data.TwoFactorRequired
import ir.novinerp.mobile.ui.components.MessageBar
import ir.novinerp.mobile.ui.theme.AppColors

class LoginViewModel(app: NovinApp) : BaseViewModel(app) {
    var server by androidx.compose.runtime.mutableStateOf(app.session.serverUrl)
    var userName by androidx.compose.runtime.mutableStateOf(app.session.lastUser ?: "")
    var password by androidx.compose.runtime.mutableStateOf("")
    var code by androidx.compose.runtime.mutableStateOf("")
    /** سرور اعلام کرده ورود دومرحله‌ای لازم است. */
    var needsCode by androidx.compose.runtime.mutableStateOf(false)

    fun login(onSuccess: () -> Unit) {
        if (userName.isBlank() || password.isBlank()) {
            error = "نام کاربری و رمز عبور را وارد کنید."
            return
        }
        launchSafe {
            val url = server.trim().let { if (it.startsWith("http")) it else "http://$it" }
            if (url != session.serverUrl) session.serverUrl = url
            try {
                session.login(userName.trim(), password, code.trim().ifBlank { null })
                onSuccess()
            } catch (e: TwoFactorRequired) {
                needsCode = true
                code = ""
                error = e.message
            }
        }
    }
}

@Composable
fun LoginScreen(onLoggedIn: () -> Unit) {
    val app = NovinApp.of(LocalContext.current)
    val vm: LoginViewModel = viewModel { LoginViewModel(app) }
    var showPassword by remember { mutableStateOf(false) }
    val ltr = MaterialTheme.typography.bodyLarge.copy(textDirection = TextDirection.Ltr)

    Box(
        Modifier.fillMaxSize().background(Brush.verticalGradient(listOf(AppColors.BrandDark, AppColors.Brand))),
        contentAlignment = Alignment.Center
    ) {
        Column(
            Modifier.verticalScroll(rememberScrollState()).imePadding().padding(20.dp).widthIn(max = 460.dp),
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            Image(painterResource(R.drawable.ic_launcher_foreground), contentDescription = null, modifier = Modifier.size(96.dp))
            Text("نوین ERP", style = MaterialTheme.typography.headlineMedium, color = Color.White)
            Text("سامانه یکپارچه مدیریت و اتوماسیون تولید", color = Color.White.copy(alpha = 0.8f), textAlign = TextAlign.Center)
            Spacer(Modifier.height(20.dp))
            Card(shape = RoundedCornerShape(20.dp), colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface)) {
                Column(Modifier.padding(20.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    Text("ورود به حساب کاربری", style = MaterialTheme.typography.titleLarge)
                    OutlinedTextField(
                        value = vm.server, onValueChange = { vm.server = it }, label = { Text("آدرس سرور") },
                        leadingIcon = { Icon(Icons.Filled.Dns, null) }, singleLine = true, textStyle = ltr,
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri, imeAction = ImeAction.Next),
                        modifier = Modifier.fillMaxWidth()
                    )
                    OutlinedTextField(
                        value = vm.userName, onValueChange = { vm.userName = it }, label = { Text("نام کاربری") },
                        leadingIcon = { Icon(Icons.Filled.Person, null) }, singleLine = true, textStyle = ltr,
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Ascii, imeAction = ImeAction.Next),
                        modifier = Modifier.fillMaxWidth()
                    )
                    OutlinedTextField(
                        value = vm.password, onValueChange = { vm.password = it }, label = { Text("رمز عبور") },
                        leadingIcon = { Icon(Icons.Filled.Lock, null) }, singleLine = true, textStyle = ltr,
                        visualTransformation = if (showPassword) VisualTransformation.None else PasswordVisualTransformation(),
                        trailingIcon = {
                            IconButton(onClick = { showPassword = !showPassword }) {
                                Icon(if (showPassword) Icons.Filled.VisibilityOff else Icons.Filled.Visibility, "نمایش رمز")
                            }
                        },
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password, imeAction = ImeAction.Done),
                        keyboardActions = KeyboardActions(onDone = { vm.login(onLoggedIn) }),
                        modifier = Modifier.fillMaxWidth()
                    )
                    if (vm.needsCode) {
                        OutlinedTextField(
                            value = vm.code, onValueChange = { vm.code = it }, label = { Text("کد تأیید دومرحله‌ای") },
                            leadingIcon = { Icon(Icons.Filled.Security, null) }, singleLine = true, textStyle = ltr,
                            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number, imeAction = ImeAction.Done),
                            keyboardActions = KeyboardActions(onDone = { vm.login(onLoggedIn) }),
                            modifier = Modifier.fillMaxWidth()
                        )
                    }
                    MessageBar(vm.error, true)
                    Button(onClick = { vm.login(onLoggedIn) }, enabled = !vm.busy, modifier = Modifier.fillMaxWidth().height(52.dp)) {
                        if (vm.busy) CircularProgressIndicator(Modifier.size(22.dp), color = Color.White, strokeWidth = 2.dp)
                        else Text("ورود")
                    }
                    Text(
                        "حساب‌های نمایشی: admin / Admin@123 — operator / Operator@123",
                        style = MaterialTheme.typography.labelSmall, color = AppColors.Muted
                    )
                }
            }
        }
    }
}
