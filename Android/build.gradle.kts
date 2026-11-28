plugins {
    alias(libs.plugins.android.application) apply false
    alias(libs.plugins.kotlin.compose) apply false
    alias(libs.plugins.kotlin.serialization) apply false
}

val buildOutputDir = rootProject.layout.projectDirectory.dir("../.build/android")
rootProject.layout.buildDirectory.set(buildOutputDir.dir("root"))
subprojects {
    layout.buildDirectory.set(buildOutputDir.dir(name))
}
