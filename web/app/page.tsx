"use client";

import { useEffect, useState } from "react";
import { api, signInToken, type Me } from "../lib/api";

export default function Home() {
  const [message, setMessage] = useState("Opening eisenberg.");

  useEffect(() => {
    async function start() {
      if (!signInToken()) {
        window.location.replace("/login");
        return;
      }
      const me = await api<Me>("/me");
      window.location.replace(me.role === "admin" ? "/admin" : "/files");
    }
    start().catch((error: Error) => setMessage(error.message));
  }, []);

  return <main><p>{message}</p></main>;
}
