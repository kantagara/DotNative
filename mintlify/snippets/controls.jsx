export const Controls = () => {
  const [name, setName] = useState("Studio");
  const [enabled, setEnabled] = useState(true);
  const [level, setLevel] = useState(40);
  return <div style={{border:"1px solid #8898b755",borderRadius:18,padding:24,display:"grid",gap:18,maxWidth:460,margin:"24px auto",accentColor:"#2855e9"}}>
    <input aria-label="Room" value={name} onChange={e=>setName(e.target.value)} style={{background:"transparent",border:"1px solid #8898b780",padding:10,borderRadius:8,color:"inherit"}}/>
    <label><input type="checkbox" role="switch" checked={enabled} onChange={e=>setEnabled(e.target.checked)}/> Enable light</label>
    <input type="range" aria-label="Brightness" min="0" max="100" value={level} onChange={e=>setLevel(Number(e.target.value))}/>
    <output aria-live="polite">{name} · {enabled ? level : 0}%</output>
    <button type="button" onClick={()=>{setName("Studio");setLevel(40);setEnabled(true)}} style={{background:"#2855e9",borderRadius:8,color:"white",padding:9}}>Reset</button>
  </div>
}
