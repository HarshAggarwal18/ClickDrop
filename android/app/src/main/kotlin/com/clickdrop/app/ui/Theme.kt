package com.clickdrop.app.ui

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.Immutable
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.sp

val Teal = Color(0xFF0F9F92)
val Iris = Color(0xFF5B4BC4)
val BrandGradient = Brush.linearGradient(listOf(Teal, Iris))
val Success = Color(0xFF1FAD66)
val Warning = Color(0xFFE59A1A)
val Danger = Color(0xFFE5484D)

@Immutable
data class Palette(
    val background: Color,
    val card: Color,
    val text: Color,
    val secondary: Color,
    val hairline: Color,
    val soft: Color,
    val brandText: Color,
)

private val LightPalette = Palette(
    background = Color(0xFFF5F5F7), card = Color.White, text = Color(0xFF1D1D1F), secondary = Color(0xFF6E6E73),
    hairline = Color(0x1F000000), soft = Color(0x0D000000), brandText = Color(0xFF0B7F74),
)
private val DarkPalette = Palette(
    background = Color.Black, card = Color(0xFF1C1C1E), text = Color(0xFFF5F5F7), secondary = Color(0xFF98989F),
    hairline = Color(0x2EFFFFFF), soft = Color(0x14FFFFFF), brandText = Color(0xFF4FE0CF),
)

val LocalPalette = staticCompositionLocalOf { LightPalette }

@Composable
fun ClickDropTheme(content: @Composable () -> Unit) {
    val dark = isSystemInDarkTheme()
    val p = if (dark) DarkPalette else LightPalette
    val scheme = if (dark) {
        darkColorScheme(primary = Color(0xFF4FE0CF), onPrimary = Color.Black, background = p.background, surface = p.card,
            onBackground = p.text, onSurface = p.text, surfaceVariant = p.card, outline = p.hairline, error = Danger)
    } else {
        lightColorScheme(primary = Teal, onPrimary = Color.White, background = p.background, surface = p.card,
            onBackground = p.text, onSurface = p.text, surfaceVariant = p.card, outline = p.hairline, error = Danger)
    }
    val base = Typography()
    val type = base.copy(
        displaySmall = TextStyle(fontSize = 34.sp, fontWeight = FontWeight.Bold, letterSpacing = 0.2.sp),
        titleLarge = TextStyle(fontSize = 22.sp, fontWeight = FontWeight.SemiBold),
        titleMedium = TextStyle(fontSize = 17.sp, fontWeight = FontWeight.SemiBold),
        bodyLarge = TextStyle(fontSize = 16.sp),
        bodyMedium = TextStyle(fontSize = 14.sp),
        labelMedium = TextStyle(fontSize = 12.sp, fontWeight = FontWeight.SemiBold, letterSpacing = 0.6.sp),
    )
    androidx.compose.runtime.CompositionLocalProvider(LocalPalette provides p) {
        MaterialTheme(colorScheme = scheme, typography = type, content = content)
    }
}
