import SwiftUI

struct FloatingHUDView: View {
    @ObservedObject var store: MonitorStore
    var onHide: () -> Void
    var onOpenSettings: () -> Void = {}
    var onResize: (CGSize) -> Void = { _ in }
    var onResizeEnd: () -> Void = {}

    var body: some View {
        VStack(spacing: 0) {
            headerBar

            if !store.isCollapsed {
                Divider()
                    .opacity(0.35)

                ScrollView(.vertical, showsIndicators: false) {
                    VStack(spacing: 8) {
                        ForEach(store.snapshots) { item in
                            ToolCardView(snapshot: item)
                        }
                    }
                    .padding(10)
                    .frame(maxWidth: .infinity, alignment: .top)
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)

                Divider()
                    .opacity(0.35)

                footerBar
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        // 色调必须放在背景层（.background），不能放 .overlay：
        // overlay 会盖在内容之上，既把文字/卡片蒙灰，又会拦截按钮点击。
        .background {
            switch store.hudTheme {
            case .light:
                Color(white: 0.98).opacity(0.88)
                    .background(.ultraThinMaterial)
            case .dark:
                Color(white: 0.10).opacity(0.86)
                    .background(.ultraThinMaterial)
            case .system:
                Rectangle().fill(.ultraThinMaterial)
            }
        }
        .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
        .overlay(
            RoundedRectangle(cornerRadius: 14, style: .continuous)
                .stroke(Color.primary.opacity(0.14), lineWidth: 1)
                .allowsHitTesting(false)
        )
        .shadow(color: Color.black.opacity(0.28), radius: 16, x: 0, y: 8)
        .preferredColorScheme(store.hudTheme.colorScheme)
    }

    private var headerBar: some View {
        HStack(spacing: 8) {
            Image(systemName: "gauge.with.dots.needle.67percent")
                .font(.system(size: 13, weight: .semibold))
                .foregroundStyle(.blue)

            Text("TokenMonitor")
                .font(.system(size: 13, weight: .semibold))

            if store.runningCount > 0 {
                Text("\(store.runningCount) 运行中")
                    .font(.system(size: 10, weight: .medium))
                    .padding(.horizontal, 6)
                    .padding(.vertical, 2)
                    .background(Color.blue.opacity(0.2))
                    .foregroundStyle(.blue)
                    .clipShape(Capsule())
            } else {
                Text("\(store.activeCount)/\(store.snapshots.count) 在线")
                    .font(.system(size: 10, weight: .medium))
                    .foregroundStyle(.secondary)
            }

            Spacer()

            Button {
                Task { await store.refreshAll() }
            } label: {
                Image(systemName: "arrow.clockwise")
                    .font(.system(size: 11, weight: .medium))
                    .rotationEffect(.degrees(store.isRefreshing ? 360 : 0))
                    .animation(store.isRefreshing ? .linear(duration: 0.8).repeatForever(autoreverses: false) : .default, value: store.isRefreshing)
                    .frame(width: 24, height: 24)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .help("立即刷新")

            Button {
                onOpenSettings()
            } label: {
                Image(systemName: "gearshape")
                    .font(.system(size: 11, weight: .medium))
                    .frame(width: 24, height: 24)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .help("设置")

            Button {
                onHide()
            } label: {
                Image(systemName: "chevron.up")
                    .font(.system(size: 11, weight: .medium))
                    .frame(width: 24, height: 24)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .help("收起到右上角菜单栏")
        }
        .padding(.horizontal, 12)
        .padding(.vertical, 9)
    }

    private var footerBar: some View {
        HStack(spacing: 4) {
            Text("更新于 \(store.lastRefreshDate.formatted(date: .omitted, time: .shortened))")
                .font(.system(size: 10))
                .foregroundStyle(.secondary)

            Spacer(minLength: 0)

            ResizeGripView(onDrag: onResize, onDragEnd: onResizeEnd)
                .frame(width: 18, height: 18)
                .help("拖拽调整浮窗大小")
        }
        .padding(.leading, 12)
        .padding(.trailing, 4)
        .padding(.vertical, 4)
    }
}

struct ToolCardView: View {
    let snapshot: ToolSnapshot

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 8) {
                ZStack {
                    if let nativeIcon = ProviderIcon.image(for: snapshot.id) {
                        Image(nsImage: nativeIcon)
                            .resizable()
                            .interpolation(.high)
                            .aspectRatio(contentMode: .fit)
                            .frame(width: 26, height: 26)
                    } else {
                        RoundedRectangle(cornerRadius: 7, style: .continuous)
                            .fill(snapshot.accentColor.opacity(0.16))
                            .frame(width: 26, height: 26)
                        Image(systemName: snapshot.iconName)
                            .font(.system(size: 12, weight: .semibold))
                            .foregroundStyle(snapshot.accentColor)
                    }
                }

                VStack(alignment: .leading, spacing: 1) {
                    HStack(spacing: 5) {
                        Text(snapshot.name)
                            .font(.system(size: 12, weight: .semibold))
                            .lineLimit(1)
                        if let model = snapshot.quota?.modelName, !model.isEmpty {
                            Text(model)
                                .font(.system(size: 9.5))
                                .foregroundStyle(.secondary)
                                .lineLimit(1)
                        }
                    }

                    if let summary = snapshot.taskSummary, !summary.isEmpty {
                        Text(summary)
                            .font(.system(size: 10))
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                    }
                }

                Spacer()

                HStack(spacing: 4) {
                    Image(systemName: snapshot.taskState.symbolName)
                        .font(.system(size: 10))
                    Text(snapshot.taskState.label)
                        .font(.system(size: 10, weight: .medium))
                }
                .foregroundStyle(snapshot.taskState.color)
                .padding(.horizontal, 6)
                .padding(.vertical, 3)
                .background(snapshot.taskState.color.opacity(0.12))
                .clipShape(Capsule())
            }

            if let quota = snapshot.quota {
                if let subQuotas = quota.subQuotas, !subQuotas.isEmpty {
                    VStack(alignment: .leading, spacing: 6) {
                        ForEach(subQuotas) { sub in
                            VStack(alignment: .leading, spacing: 3) {
                                HStack {
                                    Text(sub.label)
                                        .font(.system(size: 10, weight: .medium))
                                        .foregroundStyle(.secondary)
                                    if let reset = sub.resetDescription {
                                        Text("· \(reset)")
                                            .font(.system(size: 9.5))
                                            .foregroundStyle(.secondary)
                                    }
                                    Spacer()
                                    Text("\(Int(sub.remainingPercent))%")
                                        .font(.system(size: 10, weight: .semibold, design: .monospaced))
                                        .foregroundStyle(sub.remainingPercent < 20 ? .red : .primary)
                                }

                                GeometryReader { geo in
                                    let ratio = min(max(sub.remainingPercent / 100.0, 0), 1)
                                    ZStack(alignment: .leading) {
                                        Capsule()
                                            .fill(Color.primary.opacity(0.1))
                                        Capsule()
                                            .fill(ratio < 0.2 ? Color.red : snapshot.accentColor)
                                            .frame(width: max(geo.size.width * ratio, 4))
                                    }
                                }
                                .frame(height: 5)
                            }
                        }
                    }
                } else {
                    VStack(alignment: .leading, spacing: 3) {
                        HStack {
                            Text(quota.primaryDisplayText)
                                .font(.system(size: 10.5, weight: .medium, design: .monospaced))
                                .foregroundStyle(.primary)
                            if let reset = quota.resetDescription {
                                Text("· \(reset)")
                                    .font(.system(size: 9.5))
                                    .foregroundStyle(.secondary)
                            }
                            Spacer()
                            if quota.showsProgress, let ratio = quota.remainingRatio {
                                Text("\(Int(ratio * 100))%")
                                    .font(.system(size: 10, weight: .semibold, design: .monospaced))
                                    .foregroundStyle(ratio < 0.2 ? .red : .secondary)
                            }
                        }

                        if quota.showsProgress, let ratio = quota.remainingRatio {
                            GeometryReader { geo in
                                ZStack(alignment: .leading) {
                                    Capsule()
                                        .fill(Color.primary.opacity(0.1))
                                    Capsule()
                                        .fill(ratio < 0.2 ? Color.red : snapshot.accentColor)
                                        .frame(width: max(geo.size.width * ratio, 4))
                                }
                            }
                            .frame(height: 5)
                        }
                    }
                }
            }
        }
        .padding(9)
        .background(Color.primary.opacity(0.05))
        .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
    }
}
