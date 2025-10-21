import React, { useState } from 'react'
import { createRoot } from 'react-dom/client'
import axios from 'axios'

function App() {
  const api = import.meta.env.VITE_API ?? "http://localhost:5088"
  const [file, setFile] = useState(null)
  const [presign, setPresign] = useState(null)
  const [msg, setMsg] = useState("")

  async function presignUpload() {
    const res = await axios.post(`${api}/uploads/presign`, {
      sistema: "ZEUS_NOMINA",
      tipo: "NOVEDADES",
      sucursal: "SUC01"
    })
    setPresign(res.data)
  }

  async function doUpload() {
    if (!file || !presign) return
    await axios.put(presign.url, file, {
      headers: {"Content-Type":"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"}
    })
    setMsg("Subido a S3 (MinIO). Confirmando en backend...")
    await axios.post(`${api}/uploads/confirm`, {
      sucursalId: null, sistemaId: null, tipoDocumentoId: null,
      nombreOriginal: file.name, s3Key: presign.key, tamanoBytes: file.size
    })
    setMsg("Confirmado. Revisa /uploads en Swagger.")
  }

  return (
    <div style={{padding:20, fontFamily:'system-ui'}}>
      <h2>Nomina Local Dev</h2>
      <div style={{display:'flex', gap:8, alignItems:'center'}}>
        <button onClick={presignUpload}>1) Presign</button>
        <input type="file" accept=".xlsx" onChange={e=>setFile(e.target.files[0])}/>
        <button onClick={doUpload} disabled={!file||!presign}>2) Upload + Confirm</button>
      </div>
      <p>{msg}</p>
      {presign && <pre style={{background:'#eee', padding:10}}>{JSON.stringify(presign,null,2)}</pre>}
    </div>
  )
}
createRoot(document.getElementById('root')).render(<App />)