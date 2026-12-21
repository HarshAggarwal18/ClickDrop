package com.clickdrop.app.ui

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.PathFillType
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.graphics.vector.addPathNodes
import androidx.compose.ui.unit.dp

/** A handful of simple line-art icons, drawn here so the app doesn't need a whole icon library. */
object Icons {
    private fun icon(name: String, d: String): ImageVector =
        ImageVector.Builder(name, 24.dp, 24.dp, 24f, 24f)
            .addPath(addPathNodes(d), fill = SolidColor(Color.Black), pathFillType = PathFillType.EvenOdd)
            .build()

    val Laptop = icon("laptop", "M4,5h16a1,1 0 0 1 1,1v10H3V6a1,1 0 0 1 1,-1z M5,7v7h14V7z M1,17h22v1a1,1 0 0 1 -1,1H2a1,1 0 0 1 -1,-1z")
    val Up = icon("up", "M12,4l-6,6h4v9h4v-9h4z")
    val Down = icon("down", "M12,20l6,-6h-4V5h-4v9H6z")
    val Home = icon("home", "M12,3l9,8h-3v9h-5v-6h-2v6H6v-9H3z")
    val Inbox = icon("inbox", "M3,13h5a4,4 0 0 0 8,0h5v7H3z M5,4h14l2,7h-6a3,3 0 0 1 -6,0H3z")
    val Settings = icon("settings", "M3,6h10v2H3z M17,6h4v2h-4z M13,4h4v6h-4z M3,16h4v2H3z M11,16h10v2H11z M7,14h4v6H7z")
    val Check = icon("check", "M9,16.2l-4.2,-4.2l-1.4,1.4L9,19L21,7l-1.4,-1.4z")
    val Close = icon("close", "M19,6.4L17.6,5L12,10.6L6.4,5L5,6.4L10.6,12L5,17.6L6.4,19L12,13.4L17.6,19L19,17.6L13.4,12z")
    val Retry = icon("retry", "M17.6,6.4A8,8 0 1 0 19.7,14h-2.1A6,6 0 1 1 12,6c1.7,0 3.1,0.7 4.2,1.8L13,11h7V4z")
    val Warning = icon("warning", "M1,21h22L12,2z M13,18h-2v-2h2z M13,15h-2v-5h2z")
    val Document = icon("document", "M6,2h8l6,6v13a1,1 0 0 1 -1,1H5a1,1 0 0 1 -1,-1V3a1,1 0 0 1 1,-1z M13,3.5V9h5.5z")
    val Image = icon("image", "M3,5h18v14H3z M5,17h14l-4.5,-6l-3.5,4.5l-2.5,-3z")
    val Video = icon("video", "M3,6h13v12H3z M17,10l4,-3v10l-4,-3z")
    val Qr = icon("qr", "M3,3h8v8H3z M5,5v4h4V5z M13,3h8v8h-8z M15,5v4h4V5z M3,13h8v8H3z M5,15v4h4v-4z M13,13h3v3h-3z M18,13h3v3h-3z M13,18h3v3h-3z M18,18h3v3h-3z")
    val Share = icon("share", "M18,16a3,3 0 0 0 -2.2,1l-7,-4a3,3 0 0 0 0,-2l7,-4a3,3 0 1 0 -1,-1.7l-7,4a3,3 0 1 0 0,5.4l7,4A3,3 0 1 0 18,16z")
    val Trash = icon("trash", "M6,7h12l-1,14H7z M9,3h6l1,2h4v2H4V5h4z")
    val Photos = icon("photos", "M7,3h14v14H7z M9,5v8l3,-3.5l2.5,3l2,-2.5L19,13.5V5z M3,7h2v12h12v2H3z")
    val Shield = icon("shield", "M12,2l8,3v6c0,5 -3.4,9.4 -8,11c-4.6,-1.6 -8,-6 -8,-11V5z M10.6,15.6l6,-6l-1.4,-1.4l-4.6,4.6l-2.1,-2.1l-1.4,1.4z")
    val Pause = icon("pause", "M7,5h4v14H7z M13,5h4v14h-4z")
    val Folder = icon("folder", "M2,5a1,1 0 0 1 1,-1h6l2,2h10a1,1 0 0 1 1,1v12a1,1 0 0 1 -1,1H3a1,1 0 0 1 -1,-1z M4,8v10h16V8z")
    val Search = icon("search", "M10,3a7,7 0 0 1 5.6,11.2l5.1,5.1l-1.4,1.4l-5.1,-5.1A7,7 0 1 1 10,3z M10,5a5,5 0 1 0 0,10a5,5 0 0 0 0,-10z")
    val Clipboard = icon("clipboard", "M9,2h6v2h3a1,1 0 0 1 1,1v16a1,1 0 0 1 -1,1H6a1,1 0 0 1 -1,-1V5a1,1 0 0 1 1,-1h3z M10,3.5v2h4v-2z M7,6v14h10V6h-2v1H9V6z M9,10h6v1.6H9z M9,13.5h6v1.6H9z M9,17h4v1.6H9z")
    val Link = icon("link", "M10.6,13.4a1,1 0 0 1 0,-1.4l3.5,-3.5a1,1 0 1 1 1.4,1.4l-3.5,3.5a1,1 0 0 1 -1.4,0z M8.5,11.3l-2.1,2.1a3,3 0 0 0 4.2,4.2l2.1,-2.1l1.4,1.4l-2.1,2.1a5,5 0 0 1 -7.1,-7.1l2.1,-2.1z M15.5,12.7l2.1,-2.1a3,3 0 0 0 -4.2,-4.2l-2.1,2.1l-1.4,-1.4l2.1,-2.1a5,5 0 0 1 7.1,7.1l-2.1,2.1z")
    val Lock = icon("lock", "M6,10V8a6,6 0 0 1 12,0v2h1v12H5V10z M8,10h8V8a4,4 0 0 0 -8,0z")
}
