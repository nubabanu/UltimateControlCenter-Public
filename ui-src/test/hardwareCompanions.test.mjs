import test from 'node:test';
import assert from 'node:assert/strict';
import { cpuZSummary, evidenceLabel, hardwareText, resultRecord, selectedBinary, distinctSapphire, matchingSensors } from '../src/utils/hardwareCompanions.js';

test('CPU-Z import keeps only historical DRAM values and available profiles',()=>{
  const text='CPU-Z TXT Report\r\nOwner private\r\nMemory Type\tDDR5\r\nMemory Frequency 2399.8 MHz (1:24)\r\nCAS# latency (CL) 40.0\r\nXMP profile XMP-5600\r\nXMP profile XMP-5600\r\nEXPO profile EXPO-6000\r\n';
  const data=cpuZSummary(text);
  assert.deepEqual(data,{type:'DDR5',clock:2399.8,rate:4800,cas:40,profiles:['XMP-5600','EXPO-6000']});
  assert.equal(cpuZSummary(text.replace('2399.8','2792,0')).rate,5584);
  assert.equal(cpuZSummary(text.replace('CPU-Z','Fake')),null);
  assert.equal(cpuZSummary(text.replace('2399.8','999999')),null);
  assert.equal(cpuZSummary(text+' '.repeat(4194304)),null);
  assert.equal(cpuZSummary('CPU-Z TXT Report\nXMP profile XMP-5200'),null);
});
test('Fan results are manual, model specific and cannot use a single tachometer reading',()=>{
  const row={kind:'trixx',model:'one',at:Date.now(),fans:['fail','pass','unknown']};
  assert.deepEqual(resultRecord(row,'trixx','one'),row);
  assert.equal(resultRecord({...row,fans:[2600]},'trixx','one'),null);
  assert.equal(resultRecord({...row,fans:['unknown','unknown','unknown']},'trixx','one'),null);
  assert.equal(resultRecord(row,'trixx','two'),null);
  assert.equal(resultRecord(row,'occt','one'),null);
  assert.equal(resultRecord({...row,at:0},'trixx','one'),null);
});
test('OCCT entries require a duration and a recognized test type',()=>{
  const row={kind:'occt',test:'memory',at:Date.now(),model:'local',minutes:30,result:'pass'};
  assert.deepEqual(resultRecord(row,'occt','local'),row);
  for(const patch of [{minutes:0},{minutes:1500},{minutes:1.5},{test:'auto'},{result:'ok'}])
    assert.equal(resultRecord({...row,...patch},'occt','local'),null);
});
test('One publisher match may be preselected but two require an explicit choice',()=>{
  const a={key:'a',trusted:true},b={key:'b',trusted:true},u={key:'u',trusted:false};
  const item={id:'occt',files:[a,b,u]};
  assert.equal(selectedBinary(item,{}),null);
  assert.equal(selectedBinary(item,{occt:'b'}),b);
  assert.equal(selectedBinary(item,{occt:'u'}),null);
  assert.equal(selectedBinary({...item,files:[a,u]},{}),a);
  assert.equal(selectedBinary({...item,files:[a,u]},{occt:'old'}),null);
});
test('Ambiguous cards share neither manual records nor sensor evidence',()=>{
  const a={sapphire:true,model:'one',name:'Radeon A'},b={...a,model:'two',name:'Radeon B'};
  const snap={boards:[a,b],reading:{primaryGpuName:'Radeon A',gpuFanRpm:700}};
  assert.deepEqual(distinctSapphire([a,{...a},b]),[b]);
  assert.equal(matchingSensors(snap,'one'),snap.reading);
  assert.equal(matchingSensors(snap,'two'),null);
  assert.equal(matchingSensors({...snap,boards:[a,{...a}]},'one'),null);
  assert.equal(matchingSensors({...snap,boards:[a,{...b,name:a.name}]},'one'),null);
  assert.equal(matchingSensors({...snap,boards:[{...a,sapphire:false}]},'one'),null);
});
test('Process detection and binary trust cannot establish frame delivery',()=>{
  assert.equal(evidenceLabel({files:[],signal:true}),'signal');
  assert.equal(evidenceLabel({files:[{trusted:true,running:true}]}),'running');
  assert.equal(evidenceLabel({files:[],processSeen:true}),'process');
  assert.equal(evidenceLabel({files:[{trusted:true}]}),'verified');
  assert.equal(evidenceLabel({files:[{}]}),'unverified');
  assert.equal(evidenceLabel({files:[]}), 'missing');
  for(const translations of Object.values(hardwareText)) {
    assert.equal(translations.length,3);
    assert(translations.every(Boolean));
  }
});
