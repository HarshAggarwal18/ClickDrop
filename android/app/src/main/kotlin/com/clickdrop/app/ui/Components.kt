package com.clickdrop.app.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

@Composable
fun Card(modifier: Modifier = Modifier, padding: PaddingValues = PaddingValues(18.dp), content: @Composable ColumnScope.() -> Unit) {
    Column(
        modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(20.dp))
            .background(LocalPalette.current.card)
            .padding(padding),
        content = content,
    )
}

@Composable
fun SectionLabel(text: String) {
    Text(text.uppercase(), style = MaterialTheme.typography.labelMedium, color = LocalPalette.current.secondary,
        modifier = Modifier.padding(start = 6.dp, top = 22.dp, bottom = 8.dp))
}

@Composable
fun Secondary(text: String, modifier: Modifier = Modifier, center: Boolean = false, size: Int = 14, color: Color? = null) {
    Text(text, modifier = modifier, color = color ?: LocalPalette.current.secondary, fontSize = size.sp,
        textAlign = if (center) TextAlign.Center else null, lineHeight = (size + 5).sp)
}

@Composable
fun PrimaryButton(text: String, modifier: Modifier = Modifier, enabled: Boolean = true, onClick: () -> Unit) {
    Box(
        modifier
            .fillMaxWidth()
            .height(52.dp)
            .alpha(if (enabled) 1f else 0.45f)
            .clip(RoundedCornerShape(16.dp))
            .background(BrandGradient)
            .clickable(enabled = enabled, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Text(text, color = Color.White, fontWeight = FontWeight.SemiBold, fontSize = 16.sp)
    }
}

@Composable
fun QuietButton(text: String, modifier: Modifier = Modifier, color: Color? = null, onClick: () -> Unit) {
    Box(
        modifier
            .clip(RoundedCornerShape(12.dp))
            .clickable(onClick = onClick)
            .padding(horizontal = 12.dp, vertical = 9.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(text, color = color ?: LocalPalette.current.brandText, fontWeight = FontWeight.SemiBold, fontSize = 15.sp)
    }
}

@Composable
fun Glyph(icon: ImageVector, size: Dp = 44.dp, gradient: Boolean = false, tint: Color? = null) {
    Box(
        Modifier
            .size(size)
            .clip(RoundedCornerShape(size * 0.3f))
            .then(if (gradient) Modifier.background(BrandGradient) else Modifier.background(LocalPalette.current.soft)),
        contentAlignment = Alignment.Center,
    ) {
        Icon(icon, contentDescription = null, modifier = Modifier.size(size * 0.5f),
            tint = if (gradient) Color.White else tint ?: LocalPalette.current.brandText)
    }
}

@Composable
fun Dot(color: Color) {
    Box(Modifier.size(8.dp).clip(CircleShape).background(color))
}

@Composable
fun Hairline() {
    Box(Modifier.fillMaxWidth().padding(vertical = 14.dp).height(1.dp).background(LocalPalette.current.hairline))
}

@Composable
fun SwitchRow(title: String, detail: String?, checked: Boolean, onChange: (Boolean) -> Unit) {
    Row(Modifier.fillMaxWidth().clickable { onChange(!checked) }, verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f)) {
            Text(title, fontWeight = FontWeight.SemiBold, fontSize = 16.sp)
            if (detail != null) {
                Spacer(Modifier.height(2.dp))
                Secondary(detail, size = 13)
            }
        }
        Spacer(Modifier.width(12.dp))
        Switch(checked = checked, onCheckedChange = onChange, colors = SwitchDefaults.colors(
            checkedTrackColor = Teal, checkedThumbColor = Color.White, checkedBorderColor = Teal,
            uncheckedTrackColor = LocalPalette.current.soft, uncheckedBorderColor = LocalPalette.current.hairline,
            uncheckedThumbColor = Color.White,
        ))
    }
}

@Composable
fun Bar(fraction: Float?, modifier: Modifier = Modifier) {
    if (fraction == null) {
        LinearProgressIndicator(modifier.fillMaxWidth().height(4.dp).clip(RoundedCornerShape(2.dp)), color = Teal,
            trackColor = LocalPalette.current.soft)
    } else {
        LinearProgressIndicator(progress = { fraction }, modifier = modifier.fillMaxWidth().height(4.dp).clip(RoundedCornerShape(2.dp)),
            color = Teal, trackColor = LocalPalette.current.soft, drawStopIndicator = {}, gapSize = 0.dp)
    }
}

@Composable
fun LargeTitle(text: String, subtitle: String? = null) {
    Column(Modifier.padding(start = 4.dp, top = 12.dp, bottom = 6.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
        Text(text, style = MaterialTheme.typography.displaySmall)
        if (subtitle != null) Secondary(subtitle)
    }
}
