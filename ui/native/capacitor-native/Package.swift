// swift-tools-version: 5.9
import PackageDescription

let package = Package(
    name: "CronusFlowCapacitorNative",
    platforms: [.iOS(.v16)],
    products: [
        .library(
            name: "CronusFlowCapacitorNative",
            targets: ["CronusFlowNativePlugin"])
    ],
    dependencies: [
        .package(url: "https://github.com/ionic-team/capacitor.git", from: "9.0.0")
    ],
    targets: [
        .target(
            name: "CronusFlowNativePlugin",
            dependencies: [
                .product(name: "Capacitor", package: "capacitor")
            ],
            path: "ios/Sources/CronusFlowNativePlugin")
    ]
)
