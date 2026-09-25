# kotlinx.serialization
-keepattributes *Annotation*, InnerClasses
-dontnote kotlinx.serialization.AnnotationsKt
-keepclassmembers class kotlinx.serialization.json.** { *** Companion; }
-keepclasseswithmembers class kotlinx.serialization.json.** { kotlinx.serialization.KSerializer serializer(...); }
-keep,includedescriptorclasses class ir.novinerp.mobile.**$$serializer { *; }
-keepclassmembers class ir.novinerp.mobile.** { *** Companion; }
-keepclasseswithmembers class ir.novinerp.mobile.** { kotlinx.serialization.KSerializer serializer(...); }
# Retrofit
-keepattributes Signature, Exceptions
-keep,allowobfuscation,allowshrinking interface retrofit2.Call
-keep,allowobfuscation,allowshrinking class kotlin.coroutines.Continuation
# SignalR / Gson / RxJava
-keep class com.microsoft.signalr.** { *; }
-dontwarn com.microsoft.signalr.**
-dontwarn org.slf4j.**
-dontwarn io.reactivex.**
# مدل‌های داده که توسط Gson (در SignalR) با Reflection پر می‌شوند
-keep class ir.novinerp.mobile.data.** { <fields>; <init>(...); }
