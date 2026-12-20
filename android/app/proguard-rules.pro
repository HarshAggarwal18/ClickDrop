# The protocol core is small; keep it whole so its JSON messages always serialize.
-keep class com.clickdrop.core.** { *; }
-keepattributes *Annotation*, InnerClasses, Signature
-dontwarn org.bouncycastle.**
-dontwarn org.conscrypt.**
-dontwarn org.openjsse.**
