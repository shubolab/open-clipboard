import AppKit
import WebKit

@MainActor
final class LinkClipPreview: NSView, WKNavigationDelegate {
    struct Browsers {
        private static let safariID = "com.apple.Safari"
        let defaultBundleID: String?
        let safariURL: URL?
        let open: @MainActor (URL, URL?) -> Void

        var alternateSafari: URL? { defaultBundleID == Self.safariID ? nil : safariURL }

        @MainActor static func system(for url: URL) -> Self {
            let workspace = NSWorkspace.shared
            let current = workspace.urlForApplication(toOpen: url).flatMap { Bundle(url: $0)?.bundleIdentifier }
            let safari = workspace.urlForApplication(withBundleIdentifier: safariID)
            return Self(defaultBundleID: current, safariURL: safari) { link, application in
                if let application {
                    workspace.open([link], withApplicationAt: application, configuration: .init(), completionHandler: nil)
                } else {
                    workspace.open(link)
                }
            }
        }
    }

    let url: URL
    private(set) var webView: WKWebView?

    private let browsers: Browsers
    private let addressView: NSView
    var addressTextView: NSTextView? { (addressView as? NSScrollView)?.documentView as? NSTextView }
    private let body = NSView()
    private let toolbar = NSStackView()
    private let action = NSButton()
    private let status = NSTextField(labelWithString: "")
    private var hasRequestedPage = false
    private var closed = false

    init(url: URL, addressView: NSView, frame: NSRect, browsers: Browsers? = nil) {
        self.url = url
        self.addressView = addressView
        self.browsers = browsers ?? .system(for: url)
        super.init(frame: frame)

        action.title = uiText("Load Web Page")
        action.bezelStyle = .rounded
        action.target = self
        action.action = #selector(togglePage)
        let title = uiText("Open in Browser")
        let browser: NSControl
        if self.browsers.alternateSafari != nil {
            let menu = NSMenu(title: uiText("Open in Safari"))
            let safari = menu.addItem(withTitle: menu.title, action: #selector(openInSafari), keyEquivalent: "")
            safari.target = self
            let button = NSComboButton(title: title, menu: menu, target: self, action: #selector(openInBrowser))
            button.style = .split
            button.setAccessibilityHelp(safari.title)
            browser = button
        } else {
            browser = NSButton(title: title, target: self, action: #selector(openInBrowser))
        }
        browser.setAccessibilityLabel(title)
        browser.isEnabled = Self.isWebURL(url)
        action.isEnabled = browser.isEnabled
        toolbar.addArrangedSubview(action)
        toolbar.addArrangedSubview(browser)
        toolbar.alignment = .centerY
        toolbar.spacing = 8
        status.font = .systemFont(ofSize: NSFont.smallSystemFontSize)
        status.textColor = .secondaryLabelColor
        status.lineBreakMode = .byTruncatingTail
        status.isHidden = true

        let header = NSStackView(views: [toolbar, status])
        header.orientation = .vertical
        header.alignment = .leading
        header.spacing = 4
        header.translatesAutoresizingMaskIntoConstraints = false
        body.translatesAutoresizingMaskIntoConstraints = false
        addSubview(header)
        addSubview(body)
        NSLayoutConstraint.activate([
            header.topAnchor.constraint(equalTo: topAnchor, constant: 8),
            header.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 12),
            header.trailingAnchor.constraint(lessThanOrEqualTo: trailingAnchor, constant: -12),
            body.topAnchor.constraint(equalTo: header.bottomAnchor, constant: 6),
            body.leadingAnchor.constraint(equalTo: leadingAnchor),
            body.trailingAnchor.constraint(equalTo: trailingAnchor),
            body.bottomAnchor.constraint(equalTo: bottomAnchor),
        ])
        show(addressView)
        if browser is NSComboButton, let menu = browser.menu {
            // AppKit gives both accessible segments the primary title. Only
            // relabel the arrow, leaving the primary button's action intact.
            func labelMenu(in control: NSAccessibilityProtocol) {
                for case let child as NSAccessibilityProtocol in control.accessibilityChildren() ?? [] {
                    switch child.accessibilityRole() {
                    case .menuButton: child.setAccessibilityLabel(menu.title)
                    case .group: labelMenu(in: child)
                    default: break
                    }
                }
            }
            labelMenu(in: browser)
        }
    }

    required init?(coder: NSCoder) { nil }

    override func layout() {
        // On a narrow side of the history panel, keep both actions and the
        // entire browser menu accessible instead of clipping the menu arrow.
        let width = toolbar.arrangedSubviews.reduce(toolbar.spacing) { $0 + $1.intrinsicContentSize.width }
        let stack = width > bounds.width - 24
        if (toolbar.orientation == .vertical) != stack {
            toolbar.orientation = stack ? .vertical : .horizontal
            toolbar.alignment = stack ? .leading : .centerY
        }
        super.layout()
    }

    static func pageURL(from link: String) -> URL? {
        let trimmed = link.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.contains(where: \.isWhitespace), let url = URL(string: trimmed), isWebURL(url) else { return nil }
        return url
    }

    func loadPageAutomaticallyIfNeeded() {
        guard !hasRequestedPage else { return }
        loadPage()
    }

    func close() {
        closed = true
        releasePage()
    }

    @objc func togglePage() {
        guard !closed else { return }
        if webView == nil { loadPage() }
        else { showLink() }
    }

    @objc func openInBrowser() {
        openLink(with: nil)
    }

    @objc private func openInSafari() {
        guard let safari = browsers.alternateSafari else { return }
        openLink(with: safari)
    }

    private func openLink(with application: URL?) {
        guard !closed else { return }
        let current = webView?.url ?? url
        if Self.isWebURL(current) { browsers.open(current, application) }
    }

    private func loadPage() {
        guard !closed, webView == nil, Self.isWebURL(url) else { return }
        hasRequestedPage = true
        let configuration = WKWebViewConfiguration()
        configuration.websiteDataStore = .nonPersistent()
        configuration.mediaTypesRequiringUserActionForPlayback = .all
        configuration.allowsAirPlayForMediaPlayback = false
        let view = WKWebView(frame: body.bounds, configuration: configuration)
        view.allowsLinkPreview = false
        view.navigationDelegate = self
        view.setAccessibilityLabel(uiText("Web page"))
        webView = view
        action.title = uiText("Show Link")
        updateStatus(uiText("Loading web page…"))
        show(view)
        if view.load(URLRequest(url: url)) == nil { showLink(failed: true) }
    }

    private func showLink(failed: Bool = false) {
        releasePage()
        action.title = uiText(failed ? "Retry Web Page" : "Load Web Page")
        updateStatus(failed ? uiText("Could not load the web page.") : nil)
        show(addressView)
    }

    private func show(_ view: NSView) {
        view.frame = body.bounds
        view.autoresizingMask = [.width, .height]
        body.subviews = [view]
    }

    private func updateStatus(_ message: String?) {
        status.stringValue = message ?? ""
        status.isHidden = message == nil
    }

    private func releasePage() {
        guard let view = webView else { return }
        webView = nil
        view.navigationDelegate = nil
        view.stopLoading()
        view.closeAllMediaPresentations(completionHandler: nil)
        if let window, let responder = window.firstResponder as? NSView, responder.isDescendant(of: view) {
            window.makeFirstResponder(nil)
        }
        view.removeFromSuperview()
    }

    private static func isWebURL(_ url: URL) -> Bool {
        guard let scheme = url.scheme?.lowercased(), scheme == "http" || scheme == "https" else { return false }
        return url.host?.isEmpty == false
    }

    func webView(_ webView: WKWebView, decidePolicyFor navigationAction: WKNavigationAction,
                 decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        guard self.webView === webView, let target = navigationAction.targetFrame,
              let destination = navigationAction.request.url else {
            decisionHandler(.cancel)
            return
        }
        let inlineFrame = !target.isMainFrame && (destination.absoluteString == "about:blank" || destination.scheme == "data")
        let allowed = !navigationAction.shouldPerformDownload && (Self.isWebURL(destination) || inlineFrame)
        decisionHandler(allowed ? .allow : .cancel)
        if !allowed, target.isMainFrame, webView.backForwardList.currentItem == nil { showLink(failed: true) }
    }

    func webView(_ webView: WKWebView, decidePolicyFor navigationResponse: WKNavigationResponse,
                 decisionHandler: @escaping (WKNavigationResponsePolicy) -> Void) {
        guard self.webView === webView else {
            decisionHandler(.cancel)
            return
        }
        let response = navigationResponse.response as? HTTPURLResponse
        let disposition = response?.value(forHTTPHeaderField: "Content-Disposition")
        let attachment = disposition?.split(separator: ";").first?.trimmingCharacters(in: .whitespaces).lowercased() == "attachment"
        guard navigationResponse.canShowMIMEType, !attachment else {
            decisionHandler(.cancel)
            if navigationResponse.isForMainFrame { showLink(failed: true) }
            return
        }
        decisionHandler(.allow)
    }

    func webView(_ webView: WKWebView, didStartProvisionalNavigation navigation: WKNavigation!) {
        if self.webView === webView { updateStatus(uiText("Loading web page…")) }
    }

    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
        if self.webView === webView { updateStatus(nil) }
    }

    func webView(_ webView: WKWebView, didFail navigation: WKNavigation!, withError error: Error) {
        if self.webView === webView, (error as NSError).code != NSURLErrorCancelled { showLink(failed: true) }
    }

    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: Error) {
        self.webView(webView, didFail: navigation, withError: error)
    }

    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) {
        if self.webView === webView { showLink(failed: true) }
    }
}
