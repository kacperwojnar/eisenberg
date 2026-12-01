import "./globals.css";
import { Shell } from "./shell";

export const metadata = { title: "eisenberg" };

// PUBLIC_API_URL is read when a page is served, not when the image is built, so one image fits every
// environment. The extension reads it from the meta tag below.
export const dynamic = "force-dynamic";

export default function RootLayout({ children }: { children: React.ReactNode }) {
  const publicApi = process.env.PUBLIC_API_URL || "";
  return (
    <html lang="en" data-eisenberg="web">
      <head>
        {publicApi ? <meta name="eisenberg-api" content={publicApi} /> : null}
      </head>
      <body>
        <Shell>{children}</Shell>
      </body>
    </html>
  );
}
