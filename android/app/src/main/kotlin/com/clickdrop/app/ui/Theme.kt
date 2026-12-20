package com.clickdrop.app.ui

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.Immutable
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.sp
import com.clickdrop.app.R

/*
 * Calm surfaces, one warm accent. Amber is only for the main action on a screen; cap teal only for the live
 * "connected" dot; green only for "verified".
 */
val Amber = Color(0xFFFFB01F)
val Ink = Color(0xFF1D1D1F)
val CapTeal = Color(0xFF06B6CF)
val Verified = Color(0xFF2FBF7A)
val Danger = Color(0xFFE5484D)
val Warning = Amber

/** Inter, bundled (SIL Open Font License; see assets/licenses). */
val Inter = FontFamily(
    Font(R.font.inter_regular, FontWeight.Normal),
    Font(R.font.inter_medium, FontWeight.Medium),
    Font(R.font.inter_semibold, FontWeight.SemiBold),
    Font(R.font.inter_bold, FontWeight.Bold),
)

@Immutable
data class Palette(
    val dark: Boolean,
    val background: Color,
    val card: Color,
    val raised: Color,
    val text: Color,
    val secondary: Color,
    val hairline: Color,
    val soft: Color,
    val track: Color,
    val switchOff: Color,
    val amberText: Color,
    val verifiedText: Color,
    val dangerText: Color,
    val nav: Color,
    val navIndicator: Color,
    val navSelected: Color,
    val photoTint: Color,
    val photoInk: Color,
    val videoTint: Color,
    val videoInk: Color,
    val docTint: Color,
    val docInk: Color,
    val neutralTint: Color,
    val neutralInk: Color,
    val warnTint: Color,
)

private val LightPalette = Palette(
    dark = false,
    background = Color(0xFFF5F5F7), card = Color.White, raised = Color(0xFFF5F5F7), text = Ink, secondary = Color(0xFF6E6E73),
    hairline = Color(0x12000000), soft = Color(0x0D000000), track = Color(0xFFECECEE), switchOff = Color(0xFFE3E3E8),
    amberText = Color(0xFFA85B00), verifiedText = Color(0xFF18804D), dangerText = Color(0xFFC9302C),
    nav = Color(0xF7FFFFFF), navIndicator = Color(0xFFFFF0D1), navSelected = Ink,
    photoTint = Color(0xFFFFF4E0), photoInk = Color(0xFFA85B00), videoTint = Color(0xFFEEF2FF), videoInk = Color(0xFF2B5BD7),
    docTint = Color(0xFFEAF6EF), docInk = Color(0xFF18804D), neutralTint = Color(0xFFF2F2F4), neutralInk = Color(0xFF3A3A3C),
    warnTint = Color(0x24FFB01F),
)

private val DarkPalette = Palette(
    dark = true,
    background = Color.Black, card = Color(0xFF1C1C1E), raised = Color(0xFF2C2C2E), text = Color(0xFFF5F5F7), secondary = Color(0xFFA1A1A6),
    hairline = Color(0x14FFFFFF), soft = Color(0x14FFFFFF), track = Color(0xFF3A3A3C), switchOff = Color(0xFF48484A),
    amberText = Amber, verifiedText = Color(0xFF3DD68C), dangerText = Color(0xFFFF6B6F),
    nav = Color(0xFF121212), navIndicator = Color(0x2EFFB01F), navSelected = Amber,
    photoTint = Color(0xFF3A2C12), photoInk = Amber, videoTint = Color(0xFF1F2742), videoInk = Color(0xFF8EA8FF),
    docTint = Color(0xFF15301F), docInk = Color(0xFF3DD68C), neutralTint = Color(0xFF2C2C2E), neutralInk = Color(0xFFD1D1D6),
    warnTint = Color(0x24FFB01F),
)

val LocalPalette = staticCompositionLocalOf { LightPalette }

private fun TextStyle.inter() = copy(fontFamily = Inter)

@Composable
fun ClickDropTheme(content: @Composable () -> Unit) {
    val dark = isSystemInDarkTheme()
    val p = if (dark) DarkPalette else LightPalette
    val scheme = if (dark) {
        darkColorScheme(primary = Amber, onPrimary = Ink, background = p.background, surface = p.card, surfaceContainerHigh = p.card,
            surfaceContainerLow = p.card, onBackground = p.text, onSurface = p.text, onSurfaceVariant = p.secondary,
            surfaceVariant = p.raised, outline = p.hairline, error = Danger)
    } else {
        lightColorScheme(primary = Color(0xFFA85B00), onPrimary = Color.White, background = p.background, surface = p.card,
            surfaceContainerHigh = p.card, surfaceContainerLow = p.card, onBackground = p.text, onSurface = p.text,
            onSurfaceVariant = p.secondary, surfaceVariant = p.raised, outline = p.hairline, error = Danger)
    }
    val b = Typography()
    val type = Typography(
        displayLarge = b.displayLarge.inter(), displayMedium = b.displayMedium.inter(),
        displaySmall = TextStyle(fontFamily = Inter, fontSize = 34.sp, lineHeight = 41.sp, fontWeight = FontWeight.Bold, letterSpacing = (-0.8).sp),
        headlineLarge = b.headlineLarge.inter(), headlineMedium = b.headlineMedium.inter(),
        headlineSmall = TextStyle(fontFamily = Inter, fontSize = 26.sp, lineHeight = 32.sp, fontWeight = FontWeight.Bold, letterSpacing = (-0.5).sp),
        titleLarge = TextStyle(fontFamily = Inter, fontSize = 22.sp, lineHeight = 28.sp, fontWeight = FontWeight.Bold, letterSpacing = (-0.3).sp),
        titleMedium = TextStyle(fontFamily = Inter, fontSize = 17.sp, lineHeight = 22.sp, fontWeight = FontWeight.SemiBold),
        titleSmall = b.titleSmall.inter(),
        bodyLarge = TextStyle(fontFamily = Inter, fontSize = 16.sp, lineHeight = 22.sp),
        bodyMedium = TextStyle(fontFamily = Inter, fontSize = 15.sp, lineHeight = 21.sp),
        bodySmall = TextStyle(fontFamily = Inter, fontSize = 13.sp, lineHeight = 18.sp),
        labelLarge = TextStyle(fontFamily = Inter, fontSize = 15.sp, fontWeight = FontWeight.SemiBold),
        labelMedium = TextStyle(fontFamily = Inter, fontSize = 13.sp, fontWeight = FontWeight.SemiBold),
        labelSmall = TextStyle(fontFamily = Inter, fontSize = 11.sp, fontWeight = FontWeight.Medium),
    )
    CompositionLocalProvider(LocalPalette provides p) {
        MaterialTheme(colorScheme = scheme, typography = type, content = content)
    }
}
